using System.Collections.Concurrent;
using Motus.Abstractions;

namespace Motus;

/// <summary>
/// Represents an isolated browser context with its own cookies, cache, and storage.
/// </summary>
internal sealed class BrowserContext : IBrowserContext
{
    /// <summary>
    /// Global static hook invoked whenever any page is created in any context.
    /// Used by the visual runner to detect test-created pages.
    /// </summary>
    internal static Action<Abstractions.IPage>? GlobalPageCreated;

    private readonly Browser _browser;
    private readonly IMotusSessionRegistry _registry;
    private readonly string _browserContextId;
    private readonly List<Page> _pages = [];
    private readonly ConcurrentDictionary<string, Func<object?[], Task<object?>>> _bindings = new();
    private readonly List<string> _initScripts = [];
    private readonly LifecycleHookCollection _lifecycleHooks;
    private readonly ReporterCollection _reporters;
    private readonly Dictionary<string, Abstractions.IWaitCondition> _waitConditions = new();
    private readonly SelectorStrategyRegistry _selectorStrategies = new();
    private readonly AccessibilityRuleCollection _accessibilityRules = new();
    private readonly List<(string Pattern, Func<IRoute, Task> Handler)> _contextRoutes = [];
    private readonly object _contextRouteLock = new();
    private readonly Dictionary<string, string> _extraHeaders = new();
    private readonly ContextOptions? _options;
    private readonly bool _adopted;

    // The targets this context has asked the browser for and has not finished wrapping. Target
    // discovery announces a new tab to the whole browser, so without this the tab a page was
    // asked for would also arrive as a tab that appeared on its own.
    private readonly ConcurrentDictionary<string, byte> _targetsBeingCreated = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _targetClaimGate = new(1, 1);

    private volatile bool _offline;
    private int _closed;
    private int _storageStateRestored;

    private readonly Tracing _tracing;
    private readonly ConcurrentQueue<string> _failureScreenshotPaths = new();

    internal BrowserContext(
        Browser browser,
        IMotusSessionRegistry registry,
        string browserContextId,
        ContextOptions? options = null,
        bool adopted = false)
    {
        _browser = browser;
        _registry = registry;
        _browserContextId = browserContextId;
        _options = options;
        _adopted = adopted;
        _tracing = new Tracing(registry.BrowserSession);

        // The engine reports what a plugin's hooks and reporters throw through the same logger
        // the plugins get, so it reaches the same sink.
        var pluginLog = CreateLogger(PluginLogCategory);
        _lifecycleHooks = new LifecycleHookCollection(pluginLog);
        _reporters = new ReporterCollection(pluginLog);

        if (_options?.ExtraHttpHeaders is not null)
        {
            foreach (var kv in _options.ExtraHttpHeaders)
                _extraHeaders[kv.Key] = kv.Value;
        }

        // Seeding the overlay as an init script means every page (and every navigation) picks it
        // up through the existing addScriptToEvaluateOnNewDocument loop in Page.InitializeAsync.
        if (_options?.ShowCursor == true)
            _initScripts.Add(CursorOverlayScript.Js);
    }

    public IBrowser Browser => _browser;

    public IReadOnlyList<IPage> Pages
    {
        get
        {
            lock (_pages)
                return _pages.ToList();
        }
    }

    public ITracing Tracing => _tracing;

    internal string BrowserContextId => _browserContextId;

    /// <summary>
    /// Whether this context was already open in the browser and was taken over, rather than
    /// created by Motus. An adopted context is never disposed in the browser: it belongs to
    /// whoever is using that browser, and Motus only stops watching it.
    /// </summary>
    internal bool IsAdopted => _adopted;

    internal ContextOptions? Options => _options;

    internal string? BaseURL => _options?.BaseURL;

    internal LifecycleHookCollection LifecycleHooks => _lifecycleHooks;

    internal ReporterCollection Reporters => _reporters;

    internal SelectorStrategyRegistry SelectorStrategies => _selectorStrategies;

    /// <summary>
    /// The session registry, so a page can open a session for a frame that renders in its own
    /// process rather than only for the targets this context creates.
    /// </summary>
    internal IMotusSessionRegistry SessionRegistry => _registry;

    internal AccessibilityRuleCollection AccessibilityRules => _accessibilityRules;

    internal void RegisterWaitCondition(string name, Abstractions.IWaitCondition condition)
    {
        lock (_waitConditions)
            _waitConditions[name] = condition;
    }

    internal Abstractions.IWaitCondition? GetWaitCondition(string name)
    {
        lock (_waitConditions)
            return _waitConditions.TryGetValue(name, out var c) ? c : null;
    }

    internal IReadOnlyList<string> WaitConditionNames
    {
        get
        {
            lock (_waitConditions)
                return _waitConditions.Keys.Order(StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>The category the engine logs under when a plugin it called into fails.</summary>
    internal const string PluginLogCategory = "motus.plugins";

    /// <summary>Creates a logger that writes to the sink this context's browser was launched with.</summary>
    internal IMotusLogger CreateLogger(string categoryName) => new MotusLogger(categoryName, _browser.LogSink);

    /// <summary>
    /// The test running in this context, set by <see cref="BeginTest"/>, or null when no test
    /// framework integration has said.
    /// </summary>
    internal TestInfo? CurrentTest { get; private set; }

    private long _currentTestStarted;

    /// <summary>Records that <paramref name="test"/> is now running in this context.</summary>
    internal void BeginTest(TestInfo test)
    {
        _currentTestStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        CurrentTest = test;
    }

    /// <summary>How long the test recorded by <see cref="BeginTest"/> has been running.</summary>
    internal TimeSpan CurrentTestElapsed => System.Diagnostics.Stopwatch.GetElapsedTime(_currentTestStarted);

    /// <summary>
    /// The test to name when telling reporters about something that happened in this context: the
    /// one recorded by <see cref="BeginTest"/>, else the method name the runner published, else a
    /// test with empty names when this context belongs to no test.
    /// </summary>
    internal TestInfo ReporterTestInfo => CurrentTest ?? new TestInfo(TestMethodNameContext.Current ?? string.Empty, string.Empty);

    internal PluginHost? PluginHost { get; set; }

    /// <summary>
    /// The test this context belongs to, already cleaned for use in a file name. Set by a test
    /// adapter so that a failure screenshot names the test it came from; null outside one.
    /// </summary>
    internal string? FailureArtifactLabel { get; set; }

    /// <summary>
    /// Remembers where a failure screenshot was saved, so the adapter that labeled this context can
    /// attach it to the test's result. Only labeled contexts keep these, so a long-lived context
    /// outside a test never accumulates them.
    /// </summary>
    internal void RecordFailureScreenshot(string path)
    {
        if (FailureArtifactLabel is not null)
            _failureScreenshotPaths.Enqueue(path);
    }

    /// <summary>
    /// Returns and forgets the failure screenshots recorded so far.
    /// </summary>
    internal IReadOnlyList<string> DrainFailureScreenshots()
    {
        var paths = new List<string>();
        while (_failureScreenshotPaths.TryDequeue(out var path))
            paths.Add(path);
        return paths;
    }

    public Abstractions.IPluginContext GetPluginContext() => new PluginContext(this);

    internal IReadOnlyDictionary<string, Func<object?[], Task<object?>>> Bindings => _bindings;

    internal IReadOnlyList<string> InitScripts
    {
        get
        {
            lock (_initScripts)
                return _initScripts.ToList();
        }
    }

    // --- Events ---
    public event EventHandler<IPage>? Page;
    public event EventHandler? Close;

    /// <summary>
    /// Maximum time to wait for a new page's CDP domains to initialize.
    /// Page.enable and Runtime.enable respond in milliseconds under normal
    /// conditions; a prolonged wait means the renderer crashed or is wedged.
    /// </summary>
    private static readonly TimeSpan PageInitTimeout = TimeSpan.FromSeconds(10);

    public async Task<IPage> NewPageAsync()
    {
        const int maxAttempts = 3;

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await CreatePageCoreAsync().ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (attempt < maxAttempts)
            {
                // Chrome occasionally drops a CDP response under parallel load
                // (page session suspended during initial navigation). Retry with
                // a fresh target. Non-timeout errors (disconnects) propagate
                // immediately since the browser itself is dead.
                await Task.Delay(200 * attempt).ConfigureAwait(false);
            }
        }
    }

    private async Task<Page> CreatePageCoreAsync()
    {
        string? targetId = null;
        string? sessionId = null;
        Page? page = null;

        try
        {
            // Create a target in this browser context. The claim is held across the call because
            // the browser announces the new target to whoever is watching for tabs, and can do so
            // before this call returns: without the claim, that announcement would be taken for a
            // tab the page opened and the same target would become a second page.
            await _targetClaimGate.WaitAsync().ConfigureAwait(false);
            TargetCreateTargetResult createResult;
            try
            {
                createResult = await _registry.BrowserSession.SendAsync(
                    "Target.createTarget",
                    new TargetCreateTargetParams("about:blank", BrowserContextId: _browserContextId),
                    CdpJsonContext.Default.TargetCreateTargetParams,
                    CdpJsonContext.Default.TargetCreateTargetResult,
                    CancellationToken.None).ConfigureAwait(false);

                targetId = createResult.TargetId;
                _targetsBeingCreated[targetId] = 0;
            }
            finally
            {
                _targetClaimGate.Release();
            }

            // Attach to the target to get a session
            var attachResult = await _registry.BrowserSession.SendAsync(
                "Target.attachToTarget",
                new TargetAttachToTargetParams(createResult.TargetId, Flatten: true),
                CdpJsonContext.Default.TargetAttachToTargetParams,
                CdpJsonContext.Default.TargetAttachToTargetResult,
                CancellationToken.None).ConfigureAwait(false);

            sessionId = attachResult.SessionId;
            var session = _registry.CreateSession(attachResult.SessionId);
            page = new Page(session, this, createResult.TargetId);

            using var initCts = new CancellationTokenSource(PageInitTimeout);
            await page.InitializeAsync(initCts.Token).ConfigureAwait(false);

            await ApplyContextStateToPageAsync(page).ConfigureAwait(false);

            lock (_pages)
                _pages.Add(page);

            await _lifecycleHooks.FireOnPageCreatedAsync(page).ConfigureAwait(false);
            Page?.Invoke(this, page);
            GlobalPageCreated?.Invoke(page);

            return page;
        }
        catch
        {
            // Clean up partially-created resources so they don't leak in Chrome.
            if (page is not null)
                await page.DisposeAsync().ConfigureAwait(false);

            if (sessionId is not null)
                _registry.RemoveSession(sessionId);

            if (targetId is not null)
            {
                try
                {
                    await _registry.BrowserSession.SendAsync(
                        "Target.closeTarget",
                        new TargetCloseTargetParams(targetId),
                        CdpJsonContext.Default.TargetCloseTargetParams,
                        CdpJsonContext.Default.TargetCloseTargetResult,
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort cleanup
                }
            }

            throw;
        }
        finally
        {
            // The claim is dropped only once the page is in the list, or once the target that
            // could not be built is gone, so the target is never both unclaimed and unlisted.
            if (targetId is not null)
                _targetsBeingCreated.TryRemove(targetId, out _);
        }
    }

    /// <summary>
    /// Gives a page everything the context carries: focus, its emulation options, its extra
    /// headers, its offline state, the storage state it was configured with, and a video recording
    /// when one was asked for.
    /// </summary>
    /// <remarks>
    /// Shared by a page opened by a call and a page opened by the page, because a tab that appears
    /// on its own is expected to look like the tabs beside it: the same viewport, the same user
    /// agent, and a recording if the rest of the context is being recorded. Storage state is
    /// restored once per context, and the one-shot flag it sets is what makes a later call skip it.
    /// </remarks>
    private async Task ApplyContextStateToPageAsync(Page page)
    {
        await EmulateFocusAsync(page).ConfigureAwait(false);

        // Apply context options (viewport, locale, timezone, etc.)
        await ApplyContextOptionsToPageAsync(page).ConfigureAwait(false);

        // Propagate context-level extra headers to the new page
        Dictionary<string, string> extraHeaders;
        lock (_extraHeaders)
            extraHeaders = new Dictionary<string, string>(_extraHeaders);
        if (extraHeaders.Count > 0)
        {
            await page.Session.SendAsync(
                "Network.setExtraHTTPHeaders",
                new NetworkSetExtraHttpHeadersParams(extraHeaders),
                CdpJsonContext.Default.NetworkSetExtraHttpHeadersParams,
                CdpJsonContext.Default.NetworkSetExtraHttpHeadersResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        // Propagate context-level offline state to the new page
        if (_offline)
        {
            await page.Session.SendAsync(
                "Network.emulateNetworkConditions",
                new NetworkEmulateNetworkConditionsParams(
                    Offline: true, Latency: 0,
                    DownloadThroughput: -1, UploadThroughput: -1),
                CdpJsonContext.Default.NetworkEmulateNetworkConditionsParams,
                CdpJsonContext.Default.NetworkEmulateNetworkConditionsResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        // Restore storage state (one-time per context)
        if (_options?.StorageState is not null && Interlocked.CompareExchange(ref _storageStateRestored, 1, 0) == 0)
        {
            var state = _options.StorageState;

            if (state.Cookies.Count > 0)
                await AddCookiesInternalAsync(page, state.Cookies).ConfigureAwait(false);

            if (state.Origins.Count > 0)
            {
                foreach (var origin in state.Origins)
                {
                    if (origin.LocalStorage.Count == 0)
                        continue;

                    var script = string.Join("\n", origin.LocalStorage.Select(kv =>
                        $"localStorage.setItem({System.Text.Json.JsonSerializer.Serialize(kv.Key)}, {System.Text.Json.JsonSerializer.Serialize(kv.Value)});"));

                    await page.Session.SendAsync(
                        "Runtime.evaluate",
                        new RuntimeEvaluateParams(Expression: script, ReturnByValue: true),
                        CdpJsonContext.Default.RuntimeEvaluateParams,
                        CdpJsonContext.Default.RuntimeEvaluateResult,
                        CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        // Start video recording if configured
        if (_options?.RecordVideo is { } videoOpts)
        {
            var size = videoOpts.Size ?? DeriveVideoSize(_options.Viewport);
            var path = Path.Combine(videoOpts.Dir, $"video-{Guid.NewGuid():N}.avi");
            var recorder = new VideoRecorder(page, path, size.Width, size.Height) { OwnedByContext = true };
            await recorder.StartAsync(CancellationToken.None).ConfigureAwait(false);
            page.SetVideoRecorder(recorder);
        }
    }

    /// <summary>
    /// Takes a page this context did not open into it, announcing it the same way a page this
    /// context created is announced, and telling the page that opened it that it did.
    /// </summary>
    /// <param name="page">The page to take in.</param>
    /// <param name="openerTargetId">
    /// The target of the page that opened this one, when the browser reported one. The opener is
    /// told through <see cref="Abstractions.IPage.Popup"/>, which is what lets a caller act on a
    /// tab it never asked for at the moment it appears.
    /// </param>
    /// <remarks>
    /// A context that was already open in the browser gets no context options: the viewport,
    /// locale, timezone and user agent of a tab that was already open belong to whoever opened it,
    /// and overriding them would change a browser Motus does not own. A context Motus created is
    /// the other case, and its own tabs are made to match the ones it opened itself.
    /// </remarks>
    internal async Task AdoptPageAsync(Page page, string? openerTargetId = null)
    {
        if (!_adopted)
            await ApplyContextStateToPageAsync(page).ConfigureAwait(false);

        lock (_pages)
            _pages.Add(page);

        await _lifecycleHooks.FireOnPageCreatedAsync(page).ConfigureAwait(false);
        Page?.Invoke(this, page);
        GlobalPageCreated?.Invoke(page);

        if (openerTargetId is null)
            return;

        Page? opener;
        lock (_pages)
            opener = _pages.FirstOrDefault(p => p.TargetId == openerTargetId);

        opener?.RaisePopup(page);
    }

    /// <summary>
    /// Whether this context already holds a page for the given target.
    /// </summary>
    internal bool HasPageForTarget(string targetId)
    {
        lock (_pages)
            return _pages.Any(p => p.TargetId == targetId);
    }

    /// <summary>
    /// Says whether a target the browser has just announced is this context's to wrap, which it is
    /// unless the context already holds it or is in the middle of building it.
    /// </summary>
    /// <remarks>
    /// The wait is what closes the race with a page being opened by a call: the browser can
    /// announce a target before the call that asked for it has been told its id, so an answer
    /// given without waiting would be given against a list that is one entry short.
    /// </remarks>
    internal async Task<bool> TryClaimDiscoveredTargetAsync(string targetId)
    {
        // A context that is closing has already let go of its pages, and a page added after that
        // would be one nothing ever closes.
        if (Volatile.Read(ref _closed) != 0)
            return false;

        await _targetClaimGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_targetsBeingCreated.ContainsKey(targetId))
                return false;
        }
        finally
        {
            _targetClaimGate.Release();
        }

        return !HasPageForTarget(targetId);
    }

    /// <summary>
    /// Drops the page for a target that has gone away, so its handle reports closed rather than
    /// failing obscurely on the next call. Returns whether this context held that page.
    /// </summary>
    internal async Task<bool> RetirePageAsync(string targetId)
    {
        Page? page;
        lock (_pages)
        {
            page = _pages.FirstOrDefault(p => p.TargetId == targetId);
            if (page is not null)
                _pages.Remove(page);
        }

        if (page is null)
            return false;

        await _lifecycleHooks.FireOnPageClosedAsync(page).ConfigureAwait(false);

        var sessionId = page.Session.SessionId;

        // Local teardown only. The target is already gone, so there is nothing to close.
        await page.DisposeAsync().ConfigureAwait(false);

        if (sessionId is not null)
        {
            _registry.RemoveSession(sessionId);
            page.Session.CleanupChannels();
        }

        return true;
    }

    private static ViewportSize DeriveVideoSize(ViewportSize? viewport)
    {
        if (viewport is null)
            return new ViewportSize(800, 600);

        // Scale down to fit within 800x800
        var scale = Math.Min(800.0 / viewport.Width, 800.0 / viewport.Height);
        if (scale >= 1.0)
            return viewport;

        return new ViewportSize((int)(viewport.Width * scale), (int)(viewport.Height * scale));
    }

    internal async Task ClosePageAsync(Page page, string targetId)
    {
        var sessionId = page.Session.SessionId;

        lock (_pages)
            _pages.Remove(page);

        try
        {
            await _registry.BrowserSession.SendAsync(
                "Target.closeTarget",
                new TargetCloseTargetParams(targetId),
                CdpJsonContext.Default.TargetCloseTargetParams,
                CdpJsonContext.Default.TargetCloseTargetResult,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CdpDisconnectedException or MotusTargetClosedException)
        {
            // Target already gone
        }

        // Clean up CDP session and event channels
        if (sessionId is not null)
        {
            _registry.RemoveSession(sessionId);
            page.Session.CleanupChannels();
        }
    }

    /// <summary>
    /// Lets go of this context without touching the browser: unloads plugins, releases pages and
    /// sessions, and leaves the context itself running.
    /// </summary>
    /// <remarks>
    /// Used when disconnecting rather than closing. Disconnecting means Motus stops driving the
    /// browser, not that anything in it goes away, so the context keeps existing and its tabs stay
    /// open. Without this the handles survive a disconnect over a dead transport and the plugin
    /// hosts are never unloaded.
    /// </remarks>
    internal Task ReleaseLocallyAsync() => CloseCoreAsync(disposeInBrowser: false);

    public Task CloseAsync() => CloseCoreAsync(disposeInBrowser: !_adopted);

    private async Task CloseCoreAsync(bool disposeInBrowser)
    {
        if (Interlocked.CompareExchange(ref _closed, 1, 0) != 0)
            return;

        // Unload plugins before closing pages
        if (PluginHost is not null)
            await PluginHost.UnloadAsync().ConfigureAwait(false);

        // Close all pages
        List<Page> pagesToClose;
        lock (_pages)
            pagesToClose = _pages.ToList();

        foreach (var page in pagesToClose)
        {
            await _lifecycleHooks.FireOnPageClosedAsync(page).ConfigureAwait(false);
            var sessionId = page.Session.SessionId;
            await page.DisposeAsync().ConfigureAwait(false);

            // Clean up session and event channels to prevent resource accumulation
            if (sessionId is not null)
            {
                _registry.RemoveSession(sessionId);
                page.Session.CleanupChannels();
            }
        }

        lock (_pages)
            _pages.Clear();

        // Release the tracing browser-gate if this context's Tracing instance still
        // holds it (i.e. the test called StartAsync but never reached StopAsync).
        // Without this, a single mishandled exception path in a tracing test would
        // deadlock every subsequent Tracing.StartAsync on the same browser.
        _tracing.ReleaseStateOnContextClose();

        _browser.RemoveContext(this);

        // Dispose the browser context. An adopted one is left alone: it was open before Motus
        // arrived, disposing it would close windows belonging to whoever is using the browser,
        // and the default context has no id to dispose in any case. A disconnect leaves every
        // context alone for the same reason. Everything above this point is local bookkeeping and
        // applies either way.
        if (disposeInBrowser)
        {
            try
            {
                await _registry.BrowserSession.SendAsync(
                    "Target.disposeBrowserContext",
                    new TargetDisposeBrowserContextParams(_browserContextId),
                    CdpJsonContext.Default.TargetDisposeBrowserContextParams,
                    CdpJsonContext.Default.TargetDisposeBrowserContextResult,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is CdpDisconnectedException or MotusTargetClosedException)
            {
                // Browser already closed
            }
        }

        Close?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    // --- Cookies ---

    public async Task<IReadOnlyList<Cookie>> CookiesAsync(IEnumerable<string>? urls = null)
    {
        var page = GetFirstPageOrThrow();
        var result = await page.Session.SendAsync(
            "Network.getCookies",
            new NetworkGetCookiesParams(urls?.ToArray()),
            CdpJsonContext.Default.NetworkGetCookiesParams,
            CdpJsonContext.Default.NetworkGetCookiesResult,
            CancellationToken.None).ConfigureAwait(false);

        return result.Cookies.Select(c => new Cookie(
            c.Name, c.Value, c.Domain, c.Path, c.Expires,
            c.HttpOnly, c.Secure, ParseSameSite(c.SameSite))).ToList();
    }

    public async Task AddCookiesAsync(IEnumerable<Cookie> cookies)
    {
        var page = GetFirstPageOrThrow();
        foreach (var cookie in cookies)
        {
            await page.Session.SendAsync(
                "Network.setCookie",
                new NetworkSetCookieParams(
                    cookie.Name, cookie.Value,
                    Domain: cookie.Domain,
                    Path: cookie.Path,
                    Secure: cookie.Secure,
                    HttpOnly: cookie.HttpOnly,
                    SameSite: cookie.SameSite.ToString(),
                    Expires: cookie.Expires > 0 ? cookie.Expires : null),
                CdpJsonContext.Default.NetworkSetCookieParams,
                CdpJsonContext.Default.NetworkSetCookieResult,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    public async Task ClearCookiesAsync()
    {
        var page = GetFirstPageOrThrow();
        await page.Session.SendAsync(
            "Network.clearBrowserCookies",
            CdpJsonContext.Default.NetworkClearBrowserCookiesResult,
            CancellationToken.None).ConfigureAwait(false);
    }

    // --- Permissions ---

    public async Task GrantPermissionsAsync(IEnumerable<string> permissions, string? origin = null)
    {
        await _registry.BrowserSession.SendAsync(
            "Browser.grantPermissions",
            new BrowserGrantPermissionsParams(
                permissions.ToArray(),
                Origin: origin,
                BrowserContextId: _browserContextId),
            CdpJsonContext.Default.BrowserGrantPermissionsParams,
            CdpJsonContext.Default.BrowserGrantPermissionsResult,
            CancellationToken.None).ConfigureAwait(false);
    }

    public async Task ClearPermissionsAsync()
    {
        await _registry.BrowserSession.SendAsync(
            "Browser.resetPermissions",
            CdpJsonContext.Default.BrowserResetPermissionsResult,
            CancellationToken.None).ConfigureAwait(false);
    }

    // --- Geolocation ---

    public async Task SetGeolocationAsync(Geolocation? geolocation)
    {
        var page = GetFirstPageOrThrow();
        CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.EmulationOverrides,
            "Geolocation override", CapabilityGuard.GetTransportDescription(page.Session));
        await page.Session.SendAsync(
            "Emulation.setGeolocationOverride",
            new EmulationSetGeolocationOverrideParams(
                geolocation?.Latitude,
                geolocation?.Longitude,
                geolocation?.Accuracy),
            CdpJsonContext.Default.EmulationSetGeolocationOverrideParams,
            CdpJsonContext.Default.EmulationSetGeolocationOverrideResult,
            CancellationToken.None).ConfigureAwait(false);
    }

    // --- Bindings & Init Scripts ---

    public async Task ExposeBindingAsync(string name, Func<object?[], Task<object?>> callback)
    {
        _bindings[name] = callback;

        // Apply to all existing pages
        List<Page> currentPages;
        lock (_pages)
            currentPages = _pages.ToList();

        foreach (var page in currentPages)
        {
            await page.ExposeBindingInternalAsync(name, callback).ConfigureAwait(false);
        }
    }

    public async Task AddInitScriptAsync(string script)
    {
        lock (_initScripts)
            _initScripts.Add(script);

        // Apply to all existing pages
        List<Page> currentPages;
        lock (_pages)
            currentPages = _pages.ToList();

        foreach (var page in currentPages)
        {
            await page.AddInitScriptInternalAsync(script).ConfigureAwait(false);
        }
    }

    // --- Network routing ---

    public async Task RouteAsync(string urlPattern, Func<IRoute, Task> handler)
    {
        lock (_contextRouteLock)
            _contextRoutes.Add((urlPattern, handler));

        List<Page> currentPages;
        lock (_pages)
            currentPages = _pages.ToList();

        foreach (var page in currentPages)
            await page.RouteAsync(urlPattern, handler).ConfigureAwait(false);
    }

    public async Task UnrouteAsync(string urlPattern, Func<IRoute, Task>? handler = null)
    {
        lock (_contextRouteLock)
        {
            if (handler is null)
                _contextRoutes.RemoveAll(r => r.Pattern == urlPattern);
            else
                _contextRoutes.RemoveAll(r => r.Pattern == urlPattern && r.Handler == handler);
        }

        List<Page> currentPages;
        lock (_pages)
            currentPages = _pages.ToList();

        foreach (var page in currentPages)
            await page.UnrouteAsync(urlPattern, handler).ConfigureAwait(false);
    }

    public async Task SetOfflineAsync(bool offline)
    {
        _offline = offline;

        List<Page> currentPages;
        lock (_pages)
            currentPages = _pages.ToList();

        foreach (var page in currentPages)
        {
            await page.Session.SendAsync(
                "Network.emulateNetworkConditions",
                new NetworkEmulateNetworkConditionsParams(
                    Offline: offline, Latency: 0,
                    DownloadThroughput: -1, UploadThroughput: -1),
                CdpJsonContext.Default.NetworkEmulateNetworkConditionsParams,
                CdpJsonContext.Default.NetworkEmulateNetworkConditionsResult,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    public async Task SetExtraHTTPHeadersAsync(IDictionary<string, string> headers)
    {
        lock (_extraHeaders)
        {
            _extraHeaders.Clear();
            foreach (var kv in headers)
                _extraHeaders[kv.Key] = kv.Value;
        }

        List<Page> currentPages;
        lock (_pages)
            currentPages = _pages.ToList();

        foreach (var page in currentPages)
        {
            await page.Session.SendAsync(
                "Network.setExtraHTTPHeaders",
                new NetworkSetExtraHttpHeadersParams(new Dictionary<string, string>(headers)),
                CdpJsonContext.Default.NetworkSetExtraHttpHeadersParams,
                CdpJsonContext.Default.NetworkSetExtraHttpHeadersResult,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal (string? Pattern, Func<IRoute, Task>? Handler) FindRouteHandler(string url)
    {
        lock (_contextRouteLock)
        {
            for (int i = _contextRoutes.Count - 1; i >= 0; i--)
            {
                var (p, h) = _contextRoutes[i];
                if (Motus.Page.UrlMatchesStatic(url, p))
                    return (p, h);
            }
        }
        return (null, null);
    }

    internal bool HasAnyRoutes()
    {
        lock (_contextRouteLock)
            return _contextRoutes.Count > 0;
    }

    public async Task<StorageState> StorageStateAsync(string? path = null)
    {
        IReadOnlyList<Cookie> cookies;
        List<Page> currentPages;
        lock (_pages)
            currentPages = _pages.ToList();

        if (currentPages.Count > 0)
        {
            cookies = await CookiesAsync().ConfigureAwait(false);
        }
        else
        {
            cookies = [];
        }

        var origins = new List<OriginStorage>();
        foreach (var page in currentPages)
        {
            var url = page.Url;
            if (string.IsNullOrEmpty(url) || url == "about:blank")
                continue;

            try
            {
                var origin = new Uri(url).GetLeftPart(UriPartial.Authority);
                var result = await page.Session.SendAsync(
                    "Runtime.evaluate",
                    new RuntimeEvaluateParams(
                        Expression: "JSON.stringify(Object.fromEntries(Object.entries(localStorage)))",
                        ReturnByValue: true),
                    CdpJsonContext.Default.RuntimeEvaluateParams,
                    CdpJsonContext.Default.RuntimeEvaluateResult,
                    CancellationToken.None).ConfigureAwait(false);

                if (result.Result.Value is System.Text.Json.JsonElement el
                    && el.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var json = el.GetString();
                    if (!string.IsNullOrEmpty(json))
                    {
                        var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                        if (dict is { Count: > 0 })
                        {
                            origins.Add(new OriginStorage(origin, dict.ToList()));
                        }
                    }
                }
            }
            catch
            {
                // Skip pages where localStorage is inaccessible
            }
        }

        var state = new StorageState(cookies, origins);

        if (path is not null)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(state);
            await File.WriteAllTextAsync(path, json).ConfigureAwait(false);
        }

        return state;
    }

    // --- Helpers ---

    /// <summary>
    /// Has the page behave as though its window had focus, so <c>document.hasFocus()</c> is true
    /// and focus events fire in every page of a run at once, not only in whichever window the
    /// browser last brought forward.
    /// </summary>
    /// <remarks>
    /// A context that was already open in the browser is left alone, for the same reason its
    /// viewport is: whether its windows have focus belongs to whoever is using them. WebDriver
    /// BiDi has no equivalent command, so a Firefox page is left alone too. A Chromium build that
    /// does not know the command answers with an error, and the page goes on without it rather
    /// than failing to open. The emulation lasts as long as Motus's session on the page.
    /// </remarks>
    private async Task EmulateFocusAsync(Page page)
    {
        if (_adopted || (page.Session.Capabilities & MotusCapabilities.EmulationOverrides) == 0)
            return;

        try
        {
            await page.Session.SendAsync(
                "Emulation.setFocusEmulationEnabled",
                new EmulationSetFocusEmulationEnabledParams(Enabled: true),
                CdpJsonContext.Default.EmulationSetFocusEmulationEnabledParams,
                CdpJsonContext.Default.EmulationSetFocusEmulationEnabledResult,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (MotusProtocolException)
        {
            // Not supported by this build: the page keeps the browser's own idea of focus.
        }
    }

    private async Task ApplyContextOptionsToPageAsync(Page page)
    {
        if (_options is null)
            return;

        var desc = CapabilityGuard.GetTransportDescription(page.Session);

        if (_options.Viewport is { } viewport)
        {
            CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.EmulationOverrides,
                "Viewport emulation", desc);
            page.SetViewportInternal(viewport);
            await page.Session.SendAsync(
                "Emulation.setDeviceMetricsOverride",
                new EmulationSetDeviceMetricsOverrideParams(
                    Width: viewport.Width,
                    Height: viewport.Height,
                    DeviceScaleFactor: 1,
                    Mobile: false),
                CdpJsonContext.Default.EmulationSetDeviceMetricsOverrideParams,
                CdpJsonContext.Default.EmulationSetDeviceMetricsOverrideResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        if (_options.Locale is not null)
        {
            CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.EmulationOverrides,
                "Locale override", desc);
            await page.Session.SendAsync(
                "Emulation.setLocaleOverride",
                new EmulationSetLocaleOverrideParams(_options.Locale),
                CdpJsonContext.Default.EmulationSetLocaleOverrideParams,
                CdpJsonContext.Default.EmulationSetLocaleOverrideResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        if (_options.TimezoneId is not null)
        {
            CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.EmulationOverrides,
                "Timezone override", desc);
            await page.Session.SendAsync(
                "Emulation.setTimezoneOverride",
                new EmulationSetTimezoneOverrideParams(_options.TimezoneId),
                CdpJsonContext.Default.EmulationSetTimezoneOverrideParams,
                CdpJsonContext.Default.EmulationSetTimezoneOverrideResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        if (_options.ColorScheme is not null)
        {
            CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.EmulationOverrides,
                "Color scheme emulation", desc);
            await page.Session.SendAsync(
                "Emulation.setEmulatedMedia",
                new EmulationSetEmulatedMediaParams(
                    Features: [new EmulationMediaFeature(
                        "prefers-color-scheme",
                        _options.ColorScheme.Value.ToString().ToLowerInvariant())]),
                CdpJsonContext.Default.EmulationSetEmulatedMediaParams,
                CdpJsonContext.Default.EmulationSetEmulatedMediaResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        if (_options.UserAgent is not null)
        {
            CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.EmulationOverrides,
                "User-agent override", desc);
            await page.Session.SendAsync(
                "Emulation.setUserAgentOverride",
                new EmulationSetUserAgentOverrideParams(_options.UserAgent),
                CdpJsonContext.Default.EmulationSetUserAgentOverrideParams,
                CdpJsonContext.Default.EmulationSetUserAgentOverrideResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        if (_options.IgnoreHTTPSErrors)
        {
            CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.SecurityOverrides,
                "HTTPS error override", desc);
            await page.Session.SendAsync(
                "Security.enable",
                CdpJsonContext.Default.SecurityEnableResult,
                CancellationToken.None).ConfigureAwait(false);

            await page.Session.SendAsync(
                "Security.setIgnoreCertificateErrors",
                new SecuritySetIgnoreCertificateErrorsParams(Ignore: true),
                CdpJsonContext.Default.SecuritySetIgnoreCertificateErrorsParams,
                CdpJsonContext.Default.SecuritySetIgnoreCertificateErrorsResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        if (_options.Geolocation is not null)
        {
            CapabilityGuard.Require(page.Session.Capabilities, MotusCapabilities.EmulationOverrides,
                "Geolocation override", desc);
            await page.Session.SendAsync(
                "Emulation.setGeolocationOverride",
                new EmulationSetGeolocationOverrideParams(
                    _options.Geolocation.Latitude,
                    _options.Geolocation.Longitude,
                    _options.Geolocation.Accuracy),
                CdpJsonContext.Default.EmulationSetGeolocationOverrideParams,
                CdpJsonContext.Default.EmulationSetGeolocationOverrideResult,
                CancellationToken.None).ConfigureAwait(false);
        }

        if (_options.HttpCredentials is not null)
        {
            await page.EnableAuthHandlingAsync().ConfigureAwait(false);
        }
    }

    private async Task AddCookiesInternalAsync(Page page, IReadOnlyList<Cookie> cookies)
    {
        foreach (var cookie in cookies)
        {
            await page.Session.SendAsync(
                "Network.setCookie",
                new NetworkSetCookieParams(
                    cookie.Name, cookie.Value,
                    Domain: cookie.Domain,
                    Path: cookie.Path,
                    Secure: cookie.Secure,
                    HttpOnly: cookie.HttpOnly,
                    SameSite: cookie.SameSite.ToString(),
                    Expires: cookie.Expires > 0 ? cookie.Expires : null),
                CdpJsonContext.Default.NetworkSetCookieParams,
                CdpJsonContext.Default.NetworkSetCookieResult,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    private Page GetFirstPageOrThrow()
    {
        lock (_pages)
        {
            if (_pages.Count == 0)
                throw new InvalidOperationException(
                    "This operation requires at least one page in the context.");
            return _pages[0];
        }
    }

    private static SameSiteAttribute ParseSameSite(string sameSite) =>
        sameSite switch
        {
            "Strict" => SameSiteAttribute.Strict,
            "Lax" => SameSiteAttribute.Lax,
            "None" => SameSiteAttribute.None,
            _ => SameSiteAttribute.Lax
        };
}
