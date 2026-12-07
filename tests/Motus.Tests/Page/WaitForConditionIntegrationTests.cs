using System.Diagnostics;
using Motus.Abstractions;

namespace Motus.Tests.Page;

/// <summary>
/// <see cref="IPage.WaitForConditionAsync"/> runs a wait condition a plugin registered, on a real
/// browser.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class WaitForConditionIntegrationTests
{
    private IBrowser? _browser;
    private IPage? _page;

    [TestInitialize]
    public async Task Setup()
    {
        try
        {
            _browser = await MotusLauncher.LaunchAsync(new LaunchOptions
            {
                Headless = true,
                Plugins = [new ConditionsPlugin()],
            });
        }
        catch (FileNotFoundException)
        {
            Assert.Inconclusive("No browser found; skipping integration tests.");
            return;
        }

        _page = await _browser.NewPageAsync();
        await _page.SetContentAsync("<p>waiting</p>");
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_browser is not null)
            await _browser.DisposeAsync();
    }

    private static WaitConditionOptions Within(int ms) => new() { Timeout = ms, PollingInterval = 50 };

    [TestMethod]
    public async Task Wait_ReturnsOnceTheConditionHolds()
    {
        await _page!.EvaluateAsync<object?>("setTimeout(() => { window.ready = true; }, 200)");

        await _page.WaitForConditionAsync("ready", Within(5000));

        Assert.IsTrue(await _page.EvaluateAsync<bool>("window.ready === true"));
    }

    [TestMethod]
    public async Task UnknownName_ThrowsAtOnce_AndNamesTheRegisteredConditions()
    {
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => _page!.WaitForConditionAsync("missing", Within(5000)));

        Assert.IsTrue(sw.ElapsedMilliseconds < 1000, $"an unknown name should fail at once, took {sw.ElapsedMilliseconds} ms");
        Assert.AreEqual("conditionName", ex.ParamName);
        StringAssert.Contains(ex.Message, "'missing'");
        StringAssert.Contains(ex.Message, "'ready', 'throws'");
    }

    [TestMethod]
    public async Task ConditionThatNeverHolds_TimesOut()
    {
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsExceptionAsync<WaitTimeoutException>(
            () => _page!.WaitForConditionAsync("ready", Within(400)));

        Assert.IsTrue(sw.ElapsedMilliseconds >= 400, $"the wait should last its timeout, took {sw.ElapsedMilliseconds} ms");
        Assert.AreEqual("ready", ex.Condition);
        Assert.AreEqual(TimeSpan.FromMilliseconds(400), ex.TimeoutDuration);
        Assert.IsNull(ex.InnerException);
    }

    [TestMethod]
    public async Task ConditionThatThrows_KeepsPolling_AndTimesOutWithTheLastException()
    {
        var ex = await Assert.ThrowsExceptionAsync<WaitTimeoutException>(
            () => _page!.WaitForConditionAsync("throws", Within(400)));

        Assert.AreEqual("throws", ex.Condition);
        Assert.IsInstanceOfType<InvalidOperationException>(ex.InnerException);
        Assert.IsTrue(ThrowingCondition.Calls > 1, $"an exception should count as not yet, evaluated {ThrowingCondition.Calls} time(s)");
        StringAssert.Contains(ex.Message, "not ready yet");
    }

    [TestMethod]
    public async Task ClosingThePage_EndsTheWaitAtOnce()
    {
        var sw = Stopwatch.StartNew();
        var wait = _page!.WaitForConditionAsync("ready", Within(10_000));
        await Task.Delay(200);
        await _page.CloseAsync();

        await Assert.ThrowsExceptionAsync<MotusTargetClosedException>(() => wait);
        Assert.IsTrue(sw.ElapsedMilliseconds < 5000, $"closing the page should end the wait, took {sw.ElapsedMilliseconds} ms");
    }

    private sealed class ConditionsPlugin : IPlugin
    {
        public string PluginId => "tests.conditions";
        public string Name => "Conditions";
        public string Version => "1.0.0";
        public string? Author => null;
        public string? Description => null;

        public Task OnLoadedAsync(IPluginContext context)
        {
            context.RegisterWaitCondition(new ReadyCondition());
            context.RegisterWaitCondition(new ThrowingCondition());
            return Task.CompletedTask;
        }

        public Task OnUnloadedAsync() => Task.CompletedTask;
    }

    private sealed class ReadyCondition : IWaitCondition
    {
        public string ConditionName => "ready";

        public Task<bool> EvaluateAsync(IPage page, WaitConditionOptions? options = null) =>
            page.EvaluateAsync<bool>("window.ready === true");
    }

    private sealed class ThrowingCondition : IWaitCondition
    {
        internal static int Calls;

        public string ConditionName => "throws";

        public Task<bool> EvaluateAsync(IPage page, WaitConditionOptions? options = null)
        {
            Interlocked.Increment(ref Calls);
            throw new InvalidOperationException("not ready yet");
        }
    }
}
