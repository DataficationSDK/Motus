using System.Diagnostics;
using System.Runtime.InteropServices;
using Motus.Abstractions;

namespace Motus;

/// <summary>
/// Manages a Chromium browser instance connected via CDP.
/// </summary>
internal sealed class Browser : IBrowser
{
    private readonly IMotusTransport _transport;
    private readonly IMotusSessionRegistry _registry;
    private readonly Process? _process;
    private readonly string? _tempUserDataDir;
    private readonly bool _handleSigint;
    private readonly bool _handleSigterm;
    private readonly LaunchOptions _launchOptions;
    private readonly BrowserOutputDrain? _output;

    // Ties the browser process to this one where the connection cannot. Released once the browser
    // has been ended, never before, because letting go of it is itself what ends the browser.
    private readonly IDisposable? _processGuard;

    // Motus is responsible for ending only a browser it started. Everything that terminates the
    // browser reads this rather than testing the process field, so the two can never disagree.
    private readonly bool _ownsProcess;
    private readonly bool _adoptExistingTargets;

    private readonly List<BrowserContext> _contexts = [];
    private readonly CancellationTokenSource _browserCts = new();

    private volatile bool _isConnected;
    private int _disconnectedFlag;
    private int _closedFlag;
    private BrowserHeartbeat? _heartbeat;
    private ConsoleCancelEventHandler? _cancelHandler;

    // One per signal this browser is watching. Held so they can be released when the browser is
    // closed some other way, which is the ordinary case.
    private readonly List<PosixSignalRegistration> _signalRegistrations = [];

    /// <summary>
    /// How long a signal handler waits for the browser to close before ending it outright.
    /// </summary>
    /// <remarks>
    /// The process is on its way out for the whole of this wait, so it is short. A browser that
    /// answers takes a fraction of it; one that does not is killed rather than waited on.
    /// </remarks>
    private static readonly TimeSpan SignalCloseTimeout = TimeSpan.FromSeconds(5);

    internal Browser(
        IMotusTransport transport,
        IMotusSessionRegistry registry,
        Process? process,
        string? tempUserDataDir,
        bool handleSigint,
        bool handleSigterm,
        LaunchOptions? launchOptions = null,
        BrowserOutputDrain? output = null,
        bool adoptExistingTargets = false,
        IDisposable? processGuard = null)
    {
        _transport = transport;
        _registry = registry;
        _process = process;
        _tempUserDataDir = tempUserDataDir;
        _handleSigint = handleSigint;
        _handleSigterm = handleSigterm;
        _launchOptions = launchOptions ?? new LaunchOptions();
        _output = output;
        _processGuard = processGuard;
        _ownsProcess = process is not null;
        _adoptExistingTargets = adoptExistingTargets;

        _transport.Disconnected += OnTransportDisconnected;

        if (_ownsProcess)
        {
            _process!.EnableRaisingEvents = true;
            _process.Exited += OnProcessExited;
        }
    }

    public bool IsConnected => _isConnected;

    public bool IsHealthy => _isConnected && (_process is null || !_process.HasExited);

    public bool OwnsProcess => _ownsProcess;

    /// <summary>
    /// The browser process, when Motus started it. Null for a browser that was connected to.
    /// </summary>
    internal Process? BrowserProcess => _process;

    /// <summary>
    /// The profile directory Motus created for this browser and removes when it is disposed, or
    /// null when the caller supplied one or the browser was connected to.
    /// </summary>
    internal string? TempUserDataDir => _tempUserDataDir;

    /// <summary>Where the loggers of this browser's contexts send their messages.</summary>
    internal Action<MotusLogEntry>? LogSink => _launchOptions.LogSink;

    public string Version { get; private set; } = string.Empty;

    public IReadOnlyList<IBrowserContext> Contexts
    {
        get
        {
            lock (_contexts)
                return _contexts.ToList();
        }
    }

    public event EventHandler? Disconnected;

    internal async Task InitializeAsync(CancellationToken ct)
    {
        var response = await _registry.BrowserSession.SendAsync(
            "Browser.getVersion",
            CdpJsonContext.Default.BrowserGetVersionResult,
            ct).ConfigureAwait(false);

        Version = response.Product;
        _isConnected = true;

        RegisterSignalHandlers();

        if (_ownsProcess)
        {
            _heartbeat = new BrowserHeartbeat(_registry.BrowserSession, OnHeartbeatFailed);
            _heartbeat.Start();
        }

        await StartTargetTrackingAsync(ct).ConfigureAwait(false);
    }

    public async Task CloseAsync()
    {
        // Closing twice is not a fault. A signal handler and an explicit close can both arrive, and
        // the second must not cut short what the first is doing.
        if (Interlocked.CompareExchange(ref _closedFlag, 1, 0) != 0)
            return;

        if (!_isConnected)
        {
            // The browser was already given up on, by a lost connection or by a heartbeat that
            // stopped being answered. Neither of those ends the process: a frozen browser does not
            // leave on its own, and one left behind holds its profile directory and its port.
            UnregisterSignalHandlers();
            UnregisterProcessExitHandler();
            _browserCts.Cancel();
            await EndProcessAsync().ConfigureAwait(false);
            _processGuard?.Dispose();
            return;
        }

        _isConnected = false;

        if (_heartbeat is not null)
            await _heartbeat.DisposeAsync().ConfigureAwait(false);

        UnregisterSignalHandlers();
        UnregisterProcessExitHandler();
        _browserCts.Cancel();

        // Close all contexts. An adopted one only lets go of its pages and unloads its plugins;
        // it does not dispose the browser context, so windows belonging to whoever is using the
        // browser survive. That guard lives on the context itself.
        List<BrowserContext> contextsToClose;
        lock (_contexts)
            contextsToClose = _contexts.ToList();

        foreach (var context in contextsToClose)
        {
            await context.CloseAsync().ConfigureAwait(false);
        }

        lock (_contexts)
            _contexts.Clear();

        // A browser Motus did not start is not Motus's to end. Closing such a browser means
        // letting go of it, which is what disconnecting already does.
        if (!_ownsProcess)
        {
            await _transport.DisposeAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            await _registry.BrowserSession.SendAsync(
                "Browser.close",
                CdpJsonContext.Default.BrowserCloseResult,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CdpDisconnectedException or MotusTargetClosedException)
        {
            // Expected: browser closes the WebSocket on shutdown
        }

        // Dispose the transport to terminate the WebSocket receive loop
        await _transport.DisposeAsync().ConfigureAwait(false);

        await EndProcessAsync().ConfigureAwait(false);
        _processGuard?.Dispose();
    }

    public async Task DisconnectAsync()
    {
        // A browser Motus started cannot be left running for anyone to come back to. One on a pipe
        // exits as soon as the pipe closes, one on Windows is ended by its job object when this
        // process exits, and no endpoint is exposed for anything to reconnect through. So letting go
        // of one closes it, the same way on every platform and with every browser, rather than
        // leaving behind a browser that dies at a time that depends on where it runs.
        if (_ownsProcess)
        {
            await CloseAsync().ConfigureAwait(false);
            return;
        }

        // Claiming the close flag stops a later CloseAsync from doing anything, and keeps the
        // transport disposal below from being reported as an unexpected loss.
        if (Interlocked.CompareExchange(ref _closedFlag, 1, 0) != 0)
            return;

        _isConnected = false;

        if (_heartbeat is not null)
            await _heartbeat.DisposeAsync().ConfigureAwait(false);

        UnregisterSignalHandlers();
        UnregisterProcessExitHandler();
        _browserCts.Cancel();

        // Local teardown only. Nothing in the browser is closed, because disconnecting means Motus
        // stops driving it rather than that anything in it goes away. Without this the contexts
        // stay listed over a transport that is about to go, and their plugin hosts are never
        // unloaded.
        List<BrowserContext> contextsToRelease;
        lock (_contexts)
        {
            contextsToRelease = _contexts.ToList();
            _contexts.Clear();
        }

        foreach (var context in contextsToRelease)
        {
            try
            {
                await context.ReleaseLocallyAsync().ConfigureAwait(false);
            }
            catch
            {
                // One context that will not let go is not a reason to stay connected.
            }
        }

        await _transport.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Gives the browser process a moment to leave on its own, then ends it.
    /// </summary>
    private async Task EndProcessAsync()
    {
        if (_process is null || _process.HasExited)
            return;

        using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await _process.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It left while we were waiting on it
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Disposal ends the process itself, and the Process object with it, so a close arriving
        // afterwards has nothing left to act on.
        Interlocked.Exchange(ref _closedFlag, 1);

        if (_heartbeat is not null)
            await _heartbeat.DisposeAsync().ConfigureAwait(false);

        UnregisterSignalHandlers();
        UnregisterProcessExitHandler();
        _browserCts.Cancel();

        _isConnected = false;

        await _transport.DisposeAsync().ConfigureAwait(false);

        if (_ownsProcess)
        {
            if (!_process!.HasExited)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Process already exited
                }
            }

            _process.Dispose();
            _processGuard?.Dispose();
        }

        if (_tempUserDataDir is not null)
        {
            try
            {
                Directory.Delete(_tempUserDataDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }

        // Last, so the target pumps above have already been cancelled and nobody is still holding
        // the token. Disposal always reaches here, including after a close or a disconnect.
        _browserCts.Dispose();
    }

    /// <summary>
    /// Ends a browser this process started, synchronously and without a word to it, for a caller
    /// that is about to exit and cannot wait on anything.
    /// </summary>
    /// <remarks>
    /// A test host can be torn down within a tenth of a second of its exit beginning, which is far
    /// too little for <see cref="DisposeAsync"/> to send a close and wait for an answer. So the
    /// browser process alone is killed, and its profile directory removed after it. The browser's
    /// helper processes exit on their own once it is gone, and a kill that walks the whole process
    /// tree first has to enumerate every process on the machine, which on macOS takes several
    /// times as long as the host allows. On Windows, releasing the job object ends the helpers
    /// along with the browser. Nothing is awaited here and nothing is reported as an unexpected
    /// loss.
    /// </remarks>
    internal void TerminateForProcessExit()
    {
        Interlocked.Exchange(ref _closedFlag, 1);
        UnregisterProcessExitHandler();
        _isConnected = false;

        var exited = true;
        if (_ownsProcess)
        {
            try
            {
                if (!_process!.HasExited)
                {
                    exited = false;
                    _processGuard?.Dispose();
                    _process.Kill();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone, or past the point of being asked
            }
        }

        if (_tempUserDataDir is null)
            return;

        if (TryDeleteDirectory(_tempUserDataDir) || exited)
            return;

        // Windows will not delete files a dying process still holds open. The kill has been sent,
        // so a short wait is usually enough for one more attempt to succeed.
        try
        {
            _process!.WaitForExit(1000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        TryDeleteDirectory(_tempUserDataDir);
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch
        {
            // Best-effort cleanup
            return false;
        }
    }

    public async Task<IBrowserContext> NewContextAsync(ContextOptions? options = null)
    {
        options = ConfigMerge.ApplyConfig(options ?? new ContextOptions());

        // Asking the browser to throw the context away when this client detaches is right for a
        // browser Motus did not start, where the browser itself carries on and an abandoned
        // context would sit in it. It is wrong for one Motus started: a browser handling a detach
        // by disposing contexts does not also act on the connection having closed, and so keeps
        // running with nothing left in it, which is exactly the leak the pipe exists to prevent.
        var result = await _registry.BrowserSession.SendAsync(
            "Target.createBrowserContext",
            new TargetCreateBrowserContextParams(
                DisposeOnDetach: !_ownsProcess,
                ProxyServer: options?.Proxy?.Server),
            CdpJsonContext.Default.TargetCreateBrowserContextParams,
            CdpJsonContext.Default.TargetCreateBrowserContextResult,
            CancellationToken.None).ConfigureAwait(false);

        var context = new BrowserContext(this, _registry, result.BrowserContextId, options);

        var host = new PluginHost();
        await host.LoadAsync(_launchOptions, context).ConfigureAwait(false);
        context.PluginHost = host;

        lock (_contexts)
            _contexts.Add(context);

        if (options?.Permissions is { Count: > 0 })
            await context.GrantPermissionsAsync(options.Permissions).ConfigureAwait(false);

        return context;
    }

    public async Task<IPage> NewPageAsync(ContextOptions? options = null)
    {
        var context = await NewContextAsync(options).ConfigureAwait(false);
        return await context.NewPageAsync().ConfigureAwait(false);
    }

    internal void RemoveContext(BrowserContext context)
    {
        lock (_contexts)
            _contexts.Remove(context);
    }

    /// <summary>
    /// The CDP target type for a browser tab. Workers, service workers, and the browser target
    /// itself all come back from target discovery and are not pages.
    /// </summary>
    private const string PageTargetType = "page";

    /// <summary>
    /// Starts watching what opens and closes in the browser, so a tab a page opens for itself
    /// becomes a page of the context it belongs to rather than a window nothing can reach.
    /// </summary>
    /// <remarks>
    /// Target discovery is how a tab nobody asked for is noticed, and only a transport that
    /// multiplexes targets offers it. One that models browsing contexts its own way has nothing to
    /// discover here and must not be pushed through these semantics.
    ///
    /// Every browser is watched, whoever started it, because a tab one of Motus's own pages opens
    /// belongs to Motus wherever the browser came from. What differs is what is taken up, and that
    /// is decided per target rather than here: one in a browser context Motus did not create is
    /// dropped on arrival unless the caller asked for what was already open to be taken over. So
    /// declining that still means never being handed a window the caller did not open, and a popup
    /// from a context the caller did create is still tracked.
    /// </remarks>
    private async Task StartTargetTrackingAsync(CancellationToken ct)
    {
        if ((_registry.BrowserSession.Capabilities & MotusCapabilities.TargetMultiplexing) == 0)
            return;

        if (_adoptExistingTargets)
        {
            await AdoptExistingTargetsAsync(ct).ConfigureAwait(false);
            return;
        }

        // Listening first, because the browser replays every target it already has the moment
        // discovery is switched on, and a pump that has not subscribed yet would drop them. Nothing
        // is lost by hearing that replay: every one of those targets sits in a context Motus did not
        // create, and without adoption those are ignored on arrival.
        StartTargetLifecyclePump();

        await _registry.BrowserSession.SendAsync(
            "Target.setDiscoverTargets",
            new TargetSetDiscoverTargetsParams(Discover: true),
            CdpJsonContext.Default.TargetSetDiscoverTargetsParams,
            CdpJsonContext.Default.TargetSetDiscoverTargetsResult,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Brings the contexts and pages already open in the browser under this handle, so a caller
    /// who connected to a running browser can see and drive what is in it.
    /// </summary>
    private async Task AdoptExistingTargetsAsync(CancellationToken ct)
    {
        await _registry.BrowserSession.SendAsync(
            "Target.setDiscoverTargets",
            new TargetSetDiscoverTargetsParams(Discover: true),
            CdpJsonContext.Default.TargetSetDiscoverTargetsParams,
            CdpJsonContext.Default.TargetSetDiscoverTargetsResult,
            ct).ConfigureAwait(false);

        var targets = await _registry.BrowserSession.SendAsync(
            "Target.getTargets",
            CdpJsonContext.Default.TargetGetTargetsResult,
            ct).ConfigureAwait(false);

        foreach (var info in targets.TargetInfos)
        {
            if (info.Type != PageTargetType)
                continue;

            var context = await GetOrCreateAdoptedContextAsync(info.BrowserContextId).ConfigureAwait(false);
            await AdoptPageTargetAsync(context, info.TargetId, ct).ConfigureAwait(false);
        }

        // Only now, so the pump cannot race the enumeration above over the same target.
        StartTargetLifecyclePump();
    }

    /// <summary>
    /// Returns the adopted context for a browser context id, creating one the first time that id
    /// is seen. Targets that report no browser context belong to the browser's default one.
    /// </summary>
    private async Task<BrowserContext> GetOrCreateAdoptedContextAsync(string? browserContextId)
    {
        var id = browserContextId ?? string.Empty;

        var existing = FindAdoptedContext(id);
        if (existing is not null)
            return existing;

        var context = new BrowserContext(this, _registry, id, options: null, adopted: true);

        // Selector strategies are registered by the built-in plugins and by nothing else, so a
        // context without a plugin host cannot resolve a single locator.
        var host = new PluginHost();
        await host.LoadAsync(_launchOptions, context).ConfigureAwait(false);
        context.PluginHost = host;

        lock (_contexts)
        {
            existing = _contexts.FirstOrDefault(c => c.IsAdopted && c.BrowserContextId == id);
            if (existing is null)
            {
                _contexts.Add(context);
                return context;
            }
        }

        await host.UnloadAsync().ConfigureAwait(false);
        return existing;
    }

    private BrowserContext? FindAdoptedContext(string id)
    {
        lock (_contexts)
            return _contexts.FirstOrDefault(c => c.IsAdopted && c.BrowserContextId == id);
    }

    /// <summary>
    /// Attaches to a page target that already exists and wraps it as a page on the given context.
    /// </summary>
    /// <param name="openerTargetId">
    /// The target that opened this one, when the browser reported one. A page that opened another
    /// page is told about it, which is the only way a caller can act on a tab it did not ask for
    /// at the moment it appears.
    /// </param>
    private async Task AdoptPageTargetAsync(
        BrowserContext context,
        string targetId,
        CancellationToken ct,
        string? openerTargetId = null)
    {
        string? sessionId = null;
        Page? page = null;

        try
        {
            var attachResult = await _registry.BrowserSession.SendAsync(
                "Target.attachToTarget",
                new TargetAttachToTargetParams(targetId, Flatten: true),
                CdpJsonContext.Default.TargetAttachToTargetParams,
                CdpJsonContext.Default.TargetAttachToTargetResult,
                ct).ConfigureAwait(false);

            sessionId = attachResult.SessionId;
            var session = _registry.CreateSession(sessionId);
            page = new Page(session, context, targetId);

            // Initialization reads the frame tree, which is what gives a tab that was already open
            // its frames: it has already navigated, so enabling the Page domain replays nothing.
            await page.InitializeAsync(ct).ConfigureAwait(false);

            await context.AdoptPageAsync(page, openerTargetId).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One page that will not answer is not a reason to fail the whole connection, or to
            // drop every other page in the browser on the floor.
            if (page is not null)
                await page.DisposeAsync().ConfigureAwait(false);

            if (sessionId is not null)
                _registry.RemoveSession(sessionId);

            Console.Error.WriteLine($"Motus: a page could not be adopted ({ex.Message}).");
        }
    }

    /// <summary>
    /// Keeps the adopted view accurate while attached, so pages opened and closed by whoever else
    /// is using the browser appear and disappear rather than being a snapshot taken at connect.
    /// </summary>
    private void StartTargetLifecyclePump()
    {
        var ct = _browserCts.Token;

        _ = PumpTargetEventsAsync(
            "Target.targetCreated",
            CdpJsonContext.Default.TargetTargetCreatedEvent,
            OnTargetCreatedAsync, ct);

        _ = PumpTargetEventsAsync(
            "Target.targetDestroyed",
            CdpJsonContext.Default.TargetTargetDestroyedEvent,
            OnTargetDestroyedAsync, ct);
    }

    private async Task PumpTargetEventsAsync<T>(
        string eventName,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        Func<T, Task> handler,
        CancellationToken ct)
    {
        try
        {
            await foreach (var evt in _registry.BrowserSession
                               .SubscribeAsync(eventName, typeInfo, ct).ConfigureAwait(false))
            {
                try
                {
                    await handler(evt).ConfigureAwait(false);
                }
                catch
                {
                    // One target that cannot be handled must not end the pump for the rest.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when the browser handle is released
        }
    }

    private async Task OnTargetCreatedAsync(TargetTargetCreatedEvent evt)
    {
        var info = evt.TargetInfo;
        if (info.Type != PageTargetType)
            return;

        var id = info.BrowserContextId ?? string.Empty;

        BrowserContext? context;
        lock (_contexts)
            context = _contexts.FirstOrDefault(c => c.BrowserContextId == id);

        if (context is null)
        {
            // A tab in a browser context Motus never created belongs to whoever else is using the
            // browser. It is taken over only by a handle opened to drive what was already there;
            // a browser Motus started shows what Motus opened, and what those pages open.
            if (!_adoptExistingTargets)
                return;

            context = await GetOrCreateAdoptedContextAsync(id).ConfigureAwait(false);
        }

        // The context is asked rather than only checked for the target, because a page being built
        // right now is not in its page list yet and would otherwise be wrapped a second time here.
        if (!await context.TryClaimDiscoveredTargetAsync(info.TargetId).ConfigureAwait(false))
            return;

        await AdoptPageTargetAsync(
            context, info.TargetId, _browserCts.Token, info.OpenerId).ConfigureAwait(false);
    }

    private async Task OnTargetDestroyedAsync(TargetTargetDestroyedEvent evt)
    {
        List<BrowserContext> contexts;
        lock (_contexts)
            contexts = _contexts.ToList();

        foreach (var context in contexts)
        {
            if (await context.RetirePageAsync(evt.TargetId).ConfigureAwait(false))
                return;
        }
    }

    private void OnTransportDisconnected(Exception? ex)
    {
        if (Interlocked.CompareExchange(ref _disconnectedFlag, 1, 0) != 0)
            return;

        _isConnected = false;
        ReportUnexpectedLoss("the connection to the browser closed");
        RaiseDisconnected();
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        if (Interlocked.CompareExchange(ref _disconnectedFlag, 1, 0) != 0)
            return;

        _isConnected = false;
        ReportUnexpectedLoss("the browser exited");

        // Dispose transport to fault all pending CDP commands immediately
        _ = _transport.DisposeAsync().AsTask();

        RaiseDisconnected();
    }

    /// <summary>
    /// Tells subscribers the browser is gone, without letting one of them take the process down.
    /// </summary>
    /// <remarks>
    /// Every caller of this runs on a background callback rather than on a caller's thread: a
    /// process exit notification, the transport's receive loop, or the heartbeat. An exception
    /// escaping a thread pool callback ends the whole process, so a handler that throws would kill
    /// a test run with no test named and no browser to blame it on.
    /// </remarks>
    private void RaiseDisconnected()
    {
        try
        {
            Disconnected?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Motus: a Disconnected handler threw ({ex.Message}).");
        }
    }

    private void OnHeartbeatFailed(Exception? ex)
    {
        if (Interlocked.CompareExchange(ref _disconnectedFlag, 1, 0) != 0)
            return;

        _isConnected = false;
        ReportUnexpectedLoss("the browser stopped answering");

        // Dispose transport to fault all pending CDP commands (browser is frozen)
        _ = _transport.DisposeAsync().AsTask();

        RaiseDisconnected();
    }

    /// <summary>
    /// Says that the browser went away on its own, and what it wrote on the way.
    /// </summary>
    /// <remarks>
    /// Every command in flight is about to fail with a closed connection, which says only that the
    /// browser is gone, never why. What the browser itself wrote is the one account of that, and it
    /// goes with the process unless it is repeated here while there is still a test run to read it.
    /// A browser being shut down deliberately says nothing, because there is nothing to explain.
    /// </remarks>
    private void ReportUnexpectedLoss(string what)
    {
        if (Volatile.Read(ref _closedFlag) != 0)
            return;

        var exitCode = string.Empty;
        try
        {
            if (_process is { HasExited: true })
                exitCode = $" (exit code {_process.ExitCode})";
        }
        catch (InvalidOperationException)
        {
            // The process was disposed from under us; the reason below is worth saying regardless.
        }

        Console.Error.WriteLine($"Motus: {what}{exitCode}.{_output?.Describe()}");
    }

    private void UnregisterProcessExitHandler()
    {
        if (_process is not null)
            _process.Exited -= OnProcessExited;
    }

    /// <summary>
    /// Arranges for a browser this process started to be closed when this process is asked to end.
    /// </summary>
    /// <remarks>
    /// The signals are registered rather than the runtime's own shutdown events, because on Unix
    /// those events do not fire for a signal at all: a process sent SIGTERM or SIGINT is ended by
    /// the operating system, and nothing managed runs on the way out. A browser started here is
    /// not a child in any sense the system enforces, so unless it is closed here it keeps running
    /// after its launcher is gone, holding its profile directory and several hundred megabytes.
    ///
    /// The signals are not cancelled, so each keeps the meaning the caller expects and the process
    /// still ends. What changes is the order: the browser is closed first, while there is still
    /// something running that knows about it.
    /// </remarks>
    private void RegisterSignalHandlers()
    {
        if (_process is null)
            return;

        if (OperatingSystem.IsWindows())
        {
            // Windows has no POSIX signals. Ctrl+C arrives as a console control event instead, and
            // the handler for it runs before the process is torn down, which is the same opening.
            if (_handleSigint)
            {
                _cancelHandler = (_, _) => CloseBeforeExit();
                Console.CancelKeyPress += _cancelHandler;
            }

            return;
        }

        if (_handleSigint)
            RegisterSignal(PosixSignal.SIGINT);

        if (_handleSigterm)
        {
            RegisterSignal(PosixSignal.SIGTERM);

            // A closed terminal ends a process the same way a kill does, and leaves the same
            // browser behind, so it is covered by the same option rather than by one of its own.
            RegisterSignal(PosixSignal.SIGHUP);
        }
    }

    private void RegisterSignal(PosixSignal signal)
    {
        var registration = PosixSignalRegistration.Create(signal, _ => CloseBeforeExit());

        lock (_signalRegistrations)
            _signalRegistrations.Add(registration);
    }

    /// <summary>
    /// Closes the browser and waits for it, from somewhere that is about to end the process.
    /// </summary>
    /// <remarks>
    /// Starting the close and moving on would not do: nothing waits for a task nobody awaited, and
    /// the process would end with the close half sent. The wait is bounded so that a browser which
    /// will not answer cannot hold a shutdown open for good, and when the bound is reached the
    /// browser is ended outright, because nothing is going to come back for it afterwards.
    /// </remarks>
    private void CloseBeforeExit()
    {
        try
        {
            if (CloseAsync().Wait(SignalCloseTimeout))
                return;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Motus: closing the browser on a signal failed ({ex.Message}).");
        }

        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // It left while we were waiting on it.
        }
    }

    private void UnregisterSignalHandlers()
    {
        if (_cancelHandler is not null)
        {
            Console.CancelKeyPress -= _cancelHandler;
            _cancelHandler = null;
        }

        lock (_signalRegistrations)
        {
            foreach (var registration in _signalRegistrations)
                registration.Dispose();

            _signalRegistrations.Clear();
        }
    }
}
