using System.Diagnostics;
using Motus.Abstractions;

namespace Motus.Tests.Locator;

/// <summary>
/// Pins that an action which runs out of time reports the timeout it actually ran with, whichever
/// way that timeout was set, and that the message states the same duration.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class ActionTimeoutIntegrationTests
{
    private static IBrowser? s_browser;
    private IPage? _page;

    private const string Content = "<p>hi</p><button id=b disabled>Go</button><input id=ro readonly>";

    [ClassInitialize]
    public static async Task ClassSetup(TestContext _)
    {
        try
        {
            s_browser = await MotusLauncher.LaunchAsync(new LaunchOptions { Headless = true });
        }
        catch (FileNotFoundException)
        {
            s_browser = null;
        }
    }

    [ClassCleanup]
    public static async Task ClassTeardown()
    {
        if (s_browser is not null)
            await s_browser.DisposeAsync();
    }

    [TestInitialize]
    public async Task Setup()
    {
        if (s_browser is null)
        {
            Assert.Inconclusive("No browser found; skipping integration tests.");
            return;
        }

        _page = await s_browser.NewPageAsync();
        await _page.GotoAsync("about:blank");
        await _page.SetContentAsync(Content);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_page is not null)
            await _page.CloseAsync();
    }

    // Runs the action, which cannot succeed, and checks the exception names the timeout it was
    // given, in the property and in the message, and that the wait lasted about that long.
    private static async Task<ActionTimeoutException> AssertTimesOutAfterAsync(double timeoutMs, Func<Task> action)
    {
        var elapsed = Stopwatch.StartNew();
        var ex = await Assert.ThrowsExceptionAsync<ActionTimeoutException>(action);
        elapsed.Stop();

        Assert.AreEqual(TimeSpan.FromMilliseconds(timeoutMs), ex.TimeoutDuration);
        StringAssert.Contains(ex.Message, $"after {timeoutMs}ms");
        Assert.IsTrue(elapsed.ElapsedMilliseconds < 10_000, $"The action waited {elapsed.ElapsedMilliseconds}ms.");
        return ex;
    }

    [TestMethod]
    public async Task ClickAsync_ReportsTheTimeoutItWasGiven()
    {
        await AssertTimesOutAfterAsync(500, () => _page!.Locator("#missing").ClickAsync(500));
    }

    [TestMethod]
    public async Task ClickAsync_ReportsTheLocatorTimeout()
    {
        var locator = _page!.Locator("#missing", new LocatorOptions { Timeout = 500 });

        await AssertTimesOutAfterAsync(500, () => locator.ClickAsync());
    }

    [TestMethod]
    public async Task ClickAsync_TimeoutGivenToTheCallWinsOverTheLocatorTimeout()
    {
        var locator = _page!.Locator("#missing", new LocatorOptions { Timeout = 20_000 });

        await AssertTimesOutAfterAsync(400, () => locator.ClickAsync(400));
    }

    [TestMethod]
    public async Task ClickAsync_ReportsTheConfiguredLocatorTimeout()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Locator: new MotusLocatorConfig(Timeout: 500)));
        var locator = _page!.Locator("#missing");

        await AssertTimesOutAfterAsync(500, () => locator.ClickAsync());
    }

    [TestMethod]
    public async Task ClickAsync_AChainedLocatorKeepsTheConfiguredTimeout()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Locator: new MotusLocatorConfig(Timeout: 500)));
        var locator = _page!.Locator("body").Locator("#missing");

        await AssertTimesOutAfterAsync(500, () => locator.ClickAsync());
    }

    [TestMethod]
    public async Task ClickAsync_TheLocatorAndCallTimeoutsWinOverTheConfiguredOne()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Locator: new MotusLocatorConfig(Timeout: 20_000)));

        await AssertTimesOutAfterAsync(400, () => _page!.Locator("#missing", new LocatorOptions { Timeout = 400 }).ClickAsync());
        await AssertTimesOutAfterAsync(450, () => _page!.Locator("#missing").ClickAsync(450));
    }

    // The two tests that name a check wait longer than the rest. The check is known once one pass
    // over the element has finished, and a pass is a handful of round trips to the browser, so the
    // timeout only has to outlast the first of them on a runner that is busy with other suites.
    [TestMethod]
    public async Task ClickAsync_OnADisabledButton_ReportsTheTimeoutAndTheCheckThatFailed()
    {
        var ex = await AssertTimesOutAfterAsync(2_000, () => _page!.Locator("#b").ClickAsync(2_000));

        Assert.AreEqual("enabled", ex.FailedCheckName);
        Assert.AreEqual("element was found but is disabled", ex.ElementState);
    }

    [TestMethod]
    public async Task FillAsync_ReportsTheTimeoutItWasGiven()
    {
        await AssertTimesOutAfterAsync(500, () => _page!.Locator("#missing").FillAsync("x", 500));
    }

    [TestMethod]
    public async Task FillAsync_OnAReadOnlyInput_ReportsTheTimeoutAndTheCheckThatFailed()
    {
        var ex = await AssertTimesOutAfterAsync(2_000, () => _page!.Locator("#ro").FillAsync("x", 2_000));

        Assert.AreEqual("editable", ex.FailedCheckName);
        Assert.AreEqual("element was found but is not editable", ex.ElementState);
    }

    [TestMethod]
    public async Task ClosingThePageDuringTheWait_IsNotReportedAsATimeout()
    {
        var page = _page!;
        var click = page.Locator("#missing").ClickAsync(20_000);

        await Task.Delay(300);
        var elapsed = Stopwatch.StartNew();
        await page.CloseAsync();
        _page = null;

        var ex = await Assert.ThrowsExceptionAsync<MotusTargetClosedException>(() => click);
        Assert.AreEqual("page", ex.TargetType);
        Assert.IsTrue(elapsed.ElapsedMilliseconds < 10_000, $"The click went on for {elapsed.ElapsedMilliseconds}ms after the page closed.");
    }
}
