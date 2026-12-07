using Motus.Abstractions;
using Motus.Recorder.ActionCapture;
using Motus.Recorder.Records;
using Motus.Recorder.SelectorInference;

namespace Motus.Recorder.Tests.ActionCapture;

/// <summary>
/// Pins that a recording takes its selectors from the strategies in the order it was asked for,
/// and that a strategy name it does not know stops the recording before it starts.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class SelectorPriorityIntegrationTests
{
    private const string Html = """<button data-testid="go" id="go">Go</button>""";

    private static IBrowser? s_browser;
    private IPage? _page;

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
        await _page.SetContentAsync(Html);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_page is not null)
            await _page.CloseAsync();
    }

    private async Task<string?> RecordClickAsync(IReadOnlyList<string>? priority)
    {
        // A loaded test machine can hold a mouseup back past the default click threshold, which
        // drops the click; these tests are about the selector, not that timing.
        await using var engine = new ActionCaptureEngine(
            new ActionCaptureOptions { ClickTimeThresholdMs = 5000 },
            new SelectorInferenceOptions { SelectorPriority = priority });
        await engine.StartAsync(_page!);

        var box = await _page!.Locator("#go").BoundingBoxAsync();
        Assert.IsNotNull(box);
        await _page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await _page.Mouse.DownAsync();
        // Keeps the mouseup behind its mousedown, which reach the recorder on tasks of their own.
        await Task.Delay(100);
        await _page.Mouse.UpAsync();
        await Task.Delay(300);

        await engine.StopAsync();
        return engine.CapturedActions.Single(a => a.Source is ClickAction).Selector;
    }

    [TestMethod]
    public async Task WithoutAPriority_TheTestIdIsUsed()
    {
        Assert.AreEqual("data-testid=go", await RecordClickAsync(null));
    }

    [TestMethod]
    public async Task APriority_PutsTheNamedStrategyFirst()
    {
        var selector = await RecordClickAsync(["css"]);

        Assert.IsNotNull(selector);
        Assert.IsFalse(selector.StartsWith("data-testid=", StringComparison.Ordinal), selector);
        Assert.AreEqual("go", await _page!.Locator(selector).GetAttributeAsync("id"), selector);
    }

    [TestMethod]
    public async Task AnUnknownStrategyName_StopsTheRecordingBeforeItStarts()
    {
        await using var engine = new ActionCaptureEngine(
            inferenceOptions: new SelectorInferenceOptions { SelectorPriority = ["testid", "css"] });

        var ex = await Assert.ThrowsExceptionAsync<ArgumentException>(() => engine.StartAsync(_page!));

        StringAssert.Contains(ex.Message, "'testid'");
        StringAssert.Contains(ex.Message, "data-testid");
        Assert.IsFalse(engine.IsRecording);
    }
}
