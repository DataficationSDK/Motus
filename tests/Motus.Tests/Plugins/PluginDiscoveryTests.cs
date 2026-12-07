using Motus.Abstractions;

namespace Motus.Tests.Plugins;

[TestClass]
public class PluginDiscoveryTests
{
    private Func<IPlugin[]>[] _originalRegistered = null!;
    private Func<IPlugin[]>? _originalFactory;

    [TestInitialize]
    public void Setup()
    {
        _originalRegistered = PluginDiscovery.Registered;
        _originalFactory = PluginDiscovery.Factory;
        PluginDiscovery.Registered = [];
        PluginDiscovery.Factory = null;
    }

    [TestCleanup]
    public void Cleanup()
    {
        PluginDiscovery.Registered = _originalRegistered;
        PluginDiscovery.Factory = _originalFactory;
    }

    [TestMethod]
    public void Register_Null_Throws()
    {
        Assert.ThrowsException<ArgumentNullException>(() => PluginDiscovery.Register(null!));
    }

    [TestMethod]
    public void Register_AppendsInsteadOfReplacing()
    {
        PluginDiscovery.Register(() => [new StubPlugin("a")]);
        PluginDiscovery.Register(() => []);
        PluginDiscovery.Register(() => [new StubPlugin("b")]);

        var ids = PluginDiscovery.CreatePlugins().Select(p => p.PluginId).ToArray();

        CollectionAssert.AreEqual(new[] { "a", "b" }, ids);
    }

    [TestMethod]
    public void Register_SameFactoryTwice_CallsItOnce()
    {
        var calls = 0;
        Func<IPlugin[]> factory = () =>
        {
            calls++;
            return [new StubPlugin("once")];
        };

        PluginDiscovery.Register(factory);
        PluginDiscovery.Register(factory);

        var plugins = PluginDiscovery.CreatePlugins();

        Assert.AreEqual(1, calls, "A factory registered twice should be called once.");
        Assert.AreEqual(1, plugins.Length);
    }

    [TestMethod]
    public void CreatePlugins_IncludesLegacyFactory()
    {
        PluginDiscovery.Factory = () => [new StubPlugin("legacy")];
        PluginDiscovery.Register(() => [new StubPlugin("registered")]);

        var ids = PluginDiscovery.CreatePlugins().Select(p => p.PluginId).ToArray();

        CollectionAssert.AreEquivalent(new[] { "legacy", "registered" }, ids);
    }

    [TestMethod]
    public void CreatePlugins_CallsFactoryRegisteredWhileCreating()
    {
        // Creating a plugin can load the plugin's own assembly, whose module initializer
        // registers that assembly's registry while discovery is already running.
        Func<IPlugin[]> late = () => [new StubPlugin("late")];
        PluginDiscovery.Register(() =>
        {
            PluginDiscovery.Register(late);
            return [new StubPlugin("early")];
        });

        var ids = PluginDiscovery.CreatePlugins().Select(p => p.PluginId).ToArray();

        CollectionAssert.AreEqual(new[] { "early", "late" }, ids);
    }

    [TestMethod]
    public void Register_FromManyThreads_WhileCreating_KeepsEveryFactory()
    {
        const int count = 200;
        using var start = new ManualResetEventSlim();

        var registering = Enumerable.Range(0, count)
            .Select(i => Task.Run(() =>
            {
                start.Wait();
                PluginDiscovery.Register(() => [new StubPlugin($"p{i}")]);
            }))
            .ToArray();

        var reading = Task.Run(() =>
        {
            start.Wait();
            for (var i = 0; i < 50; i++)
                PluginDiscovery.CreatePlugins();
        });

        start.Set();
        Task.WaitAll([.. registering, reading]);

        var ids = PluginDiscovery.CreatePlugins().Select(p => p.PluginId).ToHashSet();

        Assert.AreEqual(count, PluginDiscovery.Registered.Length);
        Assert.AreEqual(count, ids.Count);
    }

    private sealed class StubPlugin(string pluginId) : IPlugin
    {
        public string PluginId { get; } = pluginId;
        public string Name => PluginId;
        public string Version => "1.0.0";
        public string? Author => null;
        public string? Description => null;
        public Task OnLoadedAsync(IPluginContext context) => Task.CompletedTask;
        public Task OnUnloadedAsync() => Task.CompletedTask;
    }
}
