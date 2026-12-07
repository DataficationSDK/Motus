using Motus.Abstractions;
using Motus.Tests.Transport;

namespace Motus.Tests.Plugins;

/// <summary>
/// What a plugin writes to the logger it gets from <see cref="IPluginContext.CreateLogger"/>, and
/// what the engine logs when a plugin it calls into throws, reaches
/// <see cref="LaunchOptions.LogSink"/>, or the standard error stream when no sink is set.
/// </summary>
[TestClass]
public class PluginLoggingTests
{
    private FakeCdpSocket _socket = null!;
    private CdpTransport _transport = null!;
    private CdpSessionRegistry _registry = null!;
    private readonly List<MotusLogEntry> _entries = [];

    [TestInitialize]
    public async Task Setup()
    {
        _socket = new FakeCdpSocket();
        _transport = new CdpTransport(_socket);
        await _transport.ConnectAsync(new Uri("ws://localhost:1234"), CancellationToken.None);
        _registry = new CdpSessionRegistry(_transport);
    }

    [TestCleanup]
    public async Task Cleanup() => await _transport.DisposeAsync();

    private async Task<Motus.BrowserContext> CreateContextAsync(LaunchOptions? launchOptions)
    {
        var browser = new Motus.Browser(_transport, _registry, process: null, tempUserDataDir: null,
                                        handleSigint: false, handleSigterm: false, launchOptions: launchOptions);
        var initTask = browser.InitializeAsync(CancellationToken.None);
        _socket.Enqueue("""{"id": 1, "result": {"protocolVersion":"1.3","product":"Chrome/120","revision":"@x","userAgent":"UA","jsVersion":"12"}}""");
        await initTask;

        _socket.QueueResponse("""{"id": 2, "result": {"browserContextId": "ctx-1"}}""");
        return (Motus.BrowserContext)await browser.NewContextAsync();
    }

    private Task<Motus.BrowserContext> CreateContextWithSinkAsync(IReadOnlyList<IPlugin>? plugins = null) =>
        CreateContextAsync(new LaunchOptions { LogSink = entry => { lock (_entries) _entries.Add(entry); }, Plugins = plugins });

    [TestMethod]
    public async Task CreateLogger_WithSink_DeliversEveryLevelWithItsCategory()
    {
        var context = await CreateContextWithSinkAsync();
        var logger = context.GetPluginContext().CreateLogger("my-plugin");
        var error = new InvalidOperationException("boom");

        logger.Log("loaded");
        logger.LogWarning("degraded");
        logger.LogError("failed", error);

        CollectionAssert.AreEqual(
            new[]
            {
                new MotusLogEntry("my-plugin", MotusLogLevel.Information, "loaded"),
                new MotusLogEntry("my-plugin", MotusLogLevel.Warning, "degraded"),
                new MotusLogEntry("my-plugin", MotusLogLevel.Error, "failed", error),
            },
            _entries);
    }

    [TestMethod]
    public async Task CreateLogger_WithoutSink_WritesWarningsAndErrorsToStandardError()
    {
        var context = await CreateContextAsync(launchOptions: null);
        var logger = context.GetPluginContext().CreateLogger("my-plugin");

        var original = Console.Error;
        var captured = new StringWriter();
        Console.SetError(captured);
        try
        {
            logger.Log("informational message");
            logger.LogWarning("warning message");
            logger.LogError("error message", new InvalidOperationException("boom"));
        }
        finally
        {
            Console.SetError(original);
        }

        var lines = captured.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        CollectionAssert.AreEqual(
            new[]
            {
                "[motus] warning my-plugin: warning message",
                "[motus] error my-plugin: error message (InvalidOperationException: boom)",
            },
            lines,
            "informational messages are dropped without a sink; warnings and errors take one line each");
    }

    [TestMethod]
    public async Task CreateLogger_SinkThatThrows_DoesNotFailTheCaller()
    {
        var context = await CreateContextAsync(new LaunchOptions { LogSink = _ => throw new InvalidOperationException("sink failed") });
        var logger = context.GetPluginContext().CreateLogger("my-plugin");

        logger.Log("informational message");
        logger.LogError("error message");
    }

    [TestMethod]
    public async Task LifecycleHookThatThrows_IsLoggedWithTheHookAndMethod()
    {
        var context = await CreateContextWithSinkAsync();
        context.GetPluginContext().RegisterLifecycleHook(new ThrowingLifecycleHook());

        await context.LifecycleHooks.FireBeforeNavigationAsync(null!, "https://example.com/");

        var entry = _entries.Single();
        Assert.AreEqual("motus.plugins", entry.Category);
        Assert.AreEqual(MotusLogLevel.Error, entry.Level);
        StringAssert.Contains(entry.Message, typeof(ThrowingLifecycleHook).FullName);
        StringAssert.Contains(entry.Message, nameof(ILifecycleHook.BeforeNavigationAsync));
        Assert.AreEqual("boom", entry.Exception?.Message);
    }

    [TestMethod]
    public async Task ReporterThatThrows_IsLoggedAndTheNextReporterStillHears()
    {
        var context = await CreateContextWithSinkAsync();
        var pluginContext = context.GetPluginContext();
        var after = new RecordingReporter();
        pluginContext.RegisterReporter(new ThrowingReporter());
        pluginContext.RegisterReporter(after);

        await context.Reporters.FireOnTestStartAsync(new TestInfo("T.M", "S"));

        CollectionAssert.AreEqual(new[] { "TestStart:T.M" }, after.Calls);
        var entry = _entries.Single();
        Assert.AreEqual("motus.plugins", entry.Category);
        Assert.AreEqual(MotusLogLevel.Error, entry.Level);
        StringAssert.Contains(entry.Message, typeof(ThrowingReporter).FullName);
        StringAssert.Contains(entry.Message, nameof(IReporter.OnTestStartAsync));
    }

    [TestMethod]
    public async Task PluginThatThrowsOnLoad_IsSkippedAndLogged()
    {
        var plugin = new LoadFailingPlugin();
        var context = await CreateContextWithSinkAsync(plugins: [plugin]);

        Assert.IsFalse(context.PluginHost!.Plugins.Contains(plugin), "a plugin that fails to load is not kept");
        var entry = _entries.Single(e => e.Category == "motus.plugins");
        Assert.AreEqual(MotusLogLevel.Error, entry.Level);
        StringAssert.Contains(entry.Message, "'load-failing'");
        StringAssert.Contains(entry.Message, nameof(IPlugin.OnLoadedAsync));
        Assert.AreEqual("cannot load", entry.Exception?.Message);
    }

    private sealed class LoadFailingPlugin : IPlugin
    {
        public string PluginId => "load-failing";
        public string Name => "Load failing";
        public string Version => "1.0.0";
        public string? Author => null;
        public string? Description => null;
        public Task OnLoadedAsync(IPluginContext context) => throw new InvalidOperationException("cannot load");
        public Task OnUnloadedAsync() => Task.CompletedTask;
    }
}
