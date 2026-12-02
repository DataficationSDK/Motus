using Motus.Abstractions;
using Motus.Recorder.PageAnalysis;
using Motus.Recorder.PomEmit;

namespace Motus.Recorder.Tests.PageAnalysis;

/// <summary>
/// Pins the text selectors that page analysis infers against a real browser: each one resolves to
/// the element it was inferred for, an element whose text sits in a child gets no text selector,
/// and the page object emits the selector unchanged.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class TextSelectorInferenceIntegrationTests
{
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
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_page is not null)
            await _page.CloseAsync();
    }

    [TestMethod]
    public async Task InferredTextSelectors_ResolveToTheElementTheyWereInferredFor()
    {
        await _page!.SetContentAsync("""
            <button id=save>Save</button>
            <button id=all>Save all</button>
            <a id=docs href="#docs"><span>Docs</span></a>
            <div id=menu role=button>Menu</div>
            """);

        var engine = PageAnalysisEngine.Create(_page, new PageAnalysisOptions
        {
            SelectorPriority = ["text", "css"],
        });
        var elements = await engine.AnalyzeAsync(_page);
        var byId = elements.ToDictionary(e => e.Info.Id!, e => e.Selector);

        Assert.AreEqual("text=\"Save\"", byId["save"]);
        Assert.AreEqual("text=Save all", byId["all"]);
        Assert.AreEqual("text=Menu", byId["menu"]);

        // The link's text is in its span, so a text selector would find the span, not the link.
        Assert.IsNotNull(byId["docs"]);
        Assert.IsFalse(byId["docs"]!.StartsWith("text=", StringComparison.Ordinal), byId["docs"]);

        foreach (var (id, selector) in byId)
        {
            var locator = _page.Locator(selector!);
            Assert.AreEqual(1, await locator.CountAsync(), selector);
            Assert.AreEqual(id, await locator.GetAttributeAsync("id"), selector);
        }

        var source = new PomEmitter().Emit(elements);
        StringAssert.Contains(source, "_page.Locator(\"text=\\\"Save\\\"\")");
        StringAssert.Contains(source, "_page.Locator(\"text=Save all\")");
    }
}
