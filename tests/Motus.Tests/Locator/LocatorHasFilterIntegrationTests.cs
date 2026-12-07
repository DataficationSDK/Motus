using System.Reflection;
using Motus.Abstractions;

namespace Motus.Tests.Locator;

/// <summary>
/// Pins that <see cref="LocatorOptions.Has"/> and <see cref="LocatorOptions.HasNot"/> keep the
/// elements that have, or do not have, a descendant the inner locator matches, through every call
/// that takes the options.
/// </summary>
/// <remarks>
/// The inner locator is resolved under each element the way a chained <c>Locator</c> call is, so
/// an index in it counts within that element. Each fixture is built so that resolving the inner
/// locator over the whole page instead gives a different answer.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class LocatorHasFilterIntegrationTests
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

    private async Task<IPage> ContentAsync(string html)
    {
        await _page!.GotoAsync("about:blank");
        await _page.SetContentAsync(html);
        return _page;
    }

    [TestMethod]
    public async Task HasAndHasNot_NarrowThroughEveryCallThatTakesOptions() =>
        await HasFilterScenarios.EveryEntryPointAsync(await ContentAsync(HasFilterScenarios.Fruit));

    [TestMethod]
    public async Task InnerLocatorWithAnotherStrategy_IsTakenUnderEachElement() =>
        await HasFilterScenarios.OtherStrategiesAsync(await ContentAsync(HasFilterScenarios.Fruit));

    [TestMethod]
    public async Task InnerLocatorFromGetByRole_IsTakenUnderEachElement()
    {
        var page = await ContentAsync(HasFilterScenarios.Fruit);

        await HasFilterScenarios.AssertMatchesAsync(
            page.Locator("li").Filter(new LocatorOptions { Has = page.GetByRole("button", "Buy") }), "Apple", "Cherry");
        await HasFilterScenarios.AssertMatchesAsync(
            page.Locator("li").Filter(new LocatorOptions { HasNot = page.GetByRole("button", "Buy") }), "Banana");
    }

    [TestMethod]
    public async Task IndexInTheInnerLocator_CountsWithinEachElement() =>
        await HasFilterScenarios.InnerIndexAsync(await ContentAsync(HasFilterScenarios.Rows));

    [TestMethod]
    public async Task NestedHas_AppliesUnderTheInnerMatches() =>
        await HasFilterScenarios.NestedAsync(await ContentAsync(HasFilterScenarios.Sections));

    [TestMethod]
    public async Task InnerLocatorThatPierces_FindsDescendantsInShadowRoots() =>
        await HasFilterScenarios.ShadowAsync(await ContentAsync(HasFilterScenarios.ShadowList));

    [TestMethod]
    public async Task FilterThatLeavesNothing_IsNamedInTheNotFoundMessage() =>
        await HasFilterScenarios.NotFoundMessageAsync(await ContentAsync(HasFilterScenarios.Fruit));

    [TestMethod]
    public async Task InnerLocatorFromAnotherPageOrNotFromMotus_IsRefusedWhenWritten()
    {
        var page = await ContentAsync(HasFilterScenarios.Fruit);
        var other = await s_browser!.NewPageAsync();
        try
        {
            HasFilterScenarios.ForeignLocators(page, other);
        }
        finally
        {
            await other.CloseAsync();
        }
    }

    [TestMethod]
    public async Task InnerLocatorFromAnotherFrame_IsRefused()
    {
        var page = _page!;
        await page.GotoAsync(
            "data:text/html,<ul><li>main <button>Buy</button></li></ul>" +
            "<iframe srcdoc=\"<ul><li>alpha <button>Buy</button></li><li>alpha-none</li></ul><script>window.marker='alpha'</script>\"></iframe>" +
            "<iframe srcdoc=\"<ul><li>beta <button>Buy</button></li></ul><script>window.marker='beta'</script>\"></iframe>");
        var (alpha, beta) = await ChildFramesAsync(page);

        // The frame's own locators narrow inside it, and a page-level locator and one built from
        // the main frame look in the same frame.
        await HasFilterScenarios.AssertMatchesAsync(
            alpha.Locator("li", new LocatorOptions { Has = alpha.Locator("button") }), "alpha");
        await HasFilterScenarios.AssertMatchesAsync(
            alpha.Locator("li", new LocatorOptions { HasNot = alpha.Locator("button") }), "alpha-none");
        await HasFilterScenarios.AssertMatchesAsync(
            page.Locator("li").Filter(new LocatorOptions { Has = page.MainFrame.Locator("button") }), "main");
        await HasFilterScenarios.AssertMatchesAsync(
            page.MainFrame.Locator("li").Filter(new LocatorOptions { Has = page.Locator("button") }), "main");

        // Two different frames are known apart when the filter is written.
        var written = Assert.ThrowsException<ArgumentException>(
            () => alpha.Locator("li", new LocatorOptions { Has = beta.Locator("button") }));
        StringAssert.Contains(written.Message, "LocatorOptions.Has takes a locator from the same frame");
        Assert.ThrowsException<ArgumentException>(
            () => alpha.Locator("li").Filter(new LocatorOptions { HasNot = beta.Locator("button") }));

        // A page-level locator looks in whichever frame is the main one, so that is settled when
        // the locator resolves, and every way of reading it fails at once rather than retrying.
        var mixed = page.Locator("li").Filter(new LocatorOptions { Has = alpha.Locator("button") });
        var resolved = await Assert.ThrowsExceptionAsync<ArgumentException>(() => mixed.CountAsync());
        StringAssert.Contains(resolved.Message, "Locator(\"button\") looks in another frame");
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => mixed.ClickAsync(timeout: 10_000));
    }

    [TestMethod]
    public async Task BatchedMatches_AreFilteredWithTheInnerMatchesPassedAlongside() =>
        await HasFilterScenarios.BatchedAsync(await ContentAsync(HasFilterScenarios.Numbered(10)));

    // The two child frames keyed by their marker, once each has a context to evaluate in.
    private static async Task<(IFrame Alpha, IFrame Beta)> ChildFramesAsync(IPage page)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            IFrame? alpha = null, beta = null;
            try
            {
                foreach (var frame in page.Frames.Where(f => f != page.MainFrame))
                {
                    var marker = await frame.EvaluateAsync<string>("window.marker");
                    if (marker == "alpha") alpha = frame;
                    else if (marker == "beta") beta = frame;
                }
            }
            catch (InvalidOperationException)
            {
                // A frame's context is not published yet.
            }

            if (alpha is not null && beta is not null)
                return (alpha, beta);
            await Task.Delay(100);
        }

        Assert.Inconclusive("The fixture's frames never became addressable.");
        return default;
    }
}

/// <summary>
/// The same filters on Firefox, where the matches, and the inner matches resolved over the frame,
/// reach the page through the WebDriver BiDi translation.
/// </summary>
[TestClass]
[TestCategory("Integration")]
[TestCategory("Firefox")]
public class LocatorHasFilterFirefoxIntegrationTests
{
    private static IBrowser? s_browser;
    private IBrowserContext? _context;
    private IPage? _page;

    [ClassInitialize]
    public static async Task ClassSetup(TestContext _)
    {
        try
        {
            BrowserFinder.Resolve(BrowserChannel.Firefox, executablePath: null);
        }
        catch (FileNotFoundException)
        {
            return;
        }

        s_browser = await MotusLauncher.LaunchAsync(
            new LaunchOptions { Headless = true, Channel = BrowserChannel.Firefox });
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
            Assert.Inconclusive("Firefox not found on this machine.");
            return;
        }

        _context = await s_browser.NewContextAsync();
        _page = await _context.NewPageAsync();
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_context is not null)
            await _context.CloseAsync();
    }

    private async Task<IPage> ContentAsync(string html)
    {
        await _page!.SetContentAsync(html);
        return _page;
    }

    [TestMethod]
    public async Task HasAndHasNot_NarrowThroughEveryCallThatTakesOptions() =>
        await HasFilterScenarios.EveryEntryPointAsync(await ContentAsync(HasFilterScenarios.Fruit));

    [TestMethod]
    public async Task InnerLocatorWithAnotherStrategy_IsTakenUnderEachElement() =>
        await HasFilterScenarios.OtherStrategiesAsync(await ContentAsync(HasFilterScenarios.Fruit));

    [TestMethod]
    public async Task IndexInTheInnerLocator_CountsWithinEachElement() =>
        await HasFilterScenarios.InnerIndexAsync(await ContentAsync(HasFilterScenarios.Rows));

    [TestMethod]
    public async Task NestedHas_AppliesUnderTheInnerMatches() =>
        await HasFilterScenarios.NestedAsync(await ContentAsync(HasFilterScenarios.Sections));

    [TestMethod]
    public async Task InnerLocatorThatPierces_FindsDescendantsInShadowRoots() =>
        await HasFilterScenarios.ShadowAsync(await ContentAsync(HasFilterScenarios.ShadowList));

    [TestMethod]
    public async Task FilterThatLeavesNothing_IsNamedInTheNotFoundMessage() =>
        await HasFilterScenarios.NotFoundMessageAsync(await ContentAsync(HasFilterScenarios.Fruit));

    [TestMethod]
    public async Task InnerLocatorFromAnotherPageOrNotFromMotus_IsRefusedWhenWritten()
    {
        var page = await ContentAsync(HasFilterScenarios.Fruit);
        var other = await _context!.NewPageAsync();
        HasFilterScenarios.ForeignLocators(page, other);
    }

    [TestMethod]
    public async Task BatchedMatches_AreFilteredWithTheInnerMatchesPassedAlongside() =>
        await HasFilterScenarios.BatchedAsync(await ContentAsync(HasFilterScenarios.Numbered(10)));
}

/// <summary>
/// The checks both engines run. Every element's text starts with a name of its own, and a locator
/// is read by count and by text together, so the two have to agree.
/// </summary>
internal static class HasFilterScenarios
{
    internal const string Fruit = """
        <ul>
          <li onclick="document.title = 'apple'">Apple <button data-testid="buy">Buy</button></li>
          <li onclick="document.title = 'banana'">Banana</li>
          <li onclick="document.title = 'cherry'">Cherry <button data-testid="buy">Buy</button></li>
        </ul>
        """;

    // An index taken over the whole page lands on r2's first <b> for Nth(1), so only a per-row
    // index keeps r3 as well.
    internal const string Rows = """
        <div class="row">r1 <b>1</b></div>
        <div class="row">r2 <b>1</b><b>2</b></div>
        <div class="row">r3 <b>1</b><b>2</b><b>3</b></div>
        """;

    // s3 has an <em>, but not inside its article.
    internal const string Sections = """
        <section>s1 <article><p>plain</p></article></section>
        <section>s2 <article><p>with <em>em</em></p></article></section>
        <section>s3 <em>loose</em> <article><p>plain</p></article></section>
        """;

    // The first item's button is inside a shadow root under it.
    internal const string ShadowList = """
        <ul>
          <li>open <span class="host"></span></li>
          <li>light <button data-testid="buy">Buy</button></li>
          <li>none</li>
        </ul>
        """;

    // Each <i> starts with its own position, and the even ones hold a <u>.
    internal static string Numbered(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(i => $"<i><b>{i}</b> {(i % 2 == 0 ? "<u>u</u>" : "")}</i>"));

    internal static async Task AssertMatchesAsync(ILocator locator, params string[] expected)
    {
        var names = (await locator.AllTextContentsAsync())
            .Select(t => t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0])
            .ToArray();
        CollectionAssert.AreEqual(expected, names,
            $"Expected [{string.Join(", ", expected)}] but read [{string.Join(", ", names)}].");
        Assert.AreEqual(expected.Length, await locator.CountAsync());
    }

    internal static async Task EveryEntryPointAsync(IPage page)
    {
        var button = page.Locator("button");

        await AssertMatchesAsync(page.Locator("li", new LocatorOptions { Has = button }), "Apple", "Cherry");
        await AssertMatchesAsync(page.Locator("li", new LocatorOptions { HasNot = button }), "Banana");

        await AssertMatchesAsync(page.MainFrame.Locator("li", new LocatorOptions { Has = page.MainFrame.Locator("button") }), "Apple", "Cherry");
        await AssertMatchesAsync(page.MainFrame.Locator("li", new LocatorOptions { HasNot = button }), "Banana");

        await AssertMatchesAsync(page.Locator("ul").Locator("li", new LocatorOptions { Has = button }), "Apple", "Cherry");
        await AssertMatchesAsync(page.Locator("ul").Locator("li", new LocatorOptions { HasNot = button }), "Banana");

        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = button }), "Apple", "Cherry");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { HasNot = button }), "Banana");

        // The options combine with each other and with HasText.
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { HasText = "Cherry", Has = button }), "Cherry");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = button, HasNot = button }));
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = button }).Filter(new LocatorOptions { HasText = "Apple" }), "Apple");

        // An inner locator that matches nothing keeps nothing, or everything for HasNot, and the
        // element itself is not one of its own descendants.
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.Locator("table") }));
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { HasNot = page.Locator("table") }), "Apple", "Banana", "Cherry");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.Locator("li") }));

        // An action reaches the element the filter kept.
        await page.Locator("li").Filter(new LocatorOptions { HasNot = button }).ClickAsync(timeout: 10_000);
        Assert.AreEqual("banana", await page.TitleAsync());
    }

    internal static async Task OtherStrategiesAsync(IPage page)
    {
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.GetByText("Buy") }), "Apple", "Cherry");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { HasNot = page.GetByText("Buy") }), "Banana");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.GetByTestId("buy") }), "Apple", "Cherry");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.Locator("text=Buy") }), "Apple", "Cherry");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.Locator("xpath=//button") }), "Apple", "Cherry");
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { HasNot = page.Locator("xpath=//button") }), "Banana");

        // Matched over the whole page, the base still counts only below the element.
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.Locator("xpath=//li") }));
        await AssertMatchesAsync(page.Locator("li").Filter(new LocatorOptions { Has = page.GetByText("Apple") }));

        // A selector for another strategy chained into the inner locator is refused, as it is on
        // any chain.
        var chained = page.Locator("li").Filter(new LocatorOptions { Has = page.Locator("ul").Locator("text=Buy") });
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => chained.CountAsync());
    }

    internal static async Task InnerIndexAsync(IPage page)
    {
        var rows = page.Locator(".row");
        var b = page.Locator("b");

        await AssertMatchesAsync(rows.Filter(new LocatorOptions { Has = b.Nth(1) }), "r2", "r3");
        await AssertMatchesAsync(rows.Filter(new LocatorOptions { Has = b.Nth(2) }), "r3");
        await AssertMatchesAsync(rows.Filter(new LocatorOptions { HasNot = b.Nth(1) }), "r1");
        await AssertMatchesAsync(rows.Filter(new LocatorOptions { Has = b.First }), "r1", "r2", "r3");
        await AssertMatchesAsync(rows.Filter(new LocatorOptions { Has = b.Last.Filter(new LocatorOptions { HasText = "2" }) }), "r2");
        await AssertMatchesAsync(rows.Filter(new LocatorOptions { Has = b.First.Filter(new LocatorOptions { HasText = "2" }) }));

        // The same with a base resolved over the frame.
        await AssertMatchesAsync(rows.Filter(new LocatorOptions { Has = page.Locator("xpath=//b").Nth(1) }), "r2", "r3");
        await AssertMatchesAsync(rows.Filter(new LocatorOptions { HasNot = page.Locator("xpath=//b").Last.Filter(new LocatorOptions { HasText = "1" }) }), "r2", "r3");
    }

    internal static async Task NestedAsync(IPage page)
    {
        var sections = page.Locator("section");
        var articleWithEm = page.Locator("article").Filter(new LocatorOptions { Has = page.Locator("em") });

        await AssertMatchesAsync(sections.Filter(new LocatorOptions { Has = page.Locator("em") }), "s2", "s3");
        await AssertMatchesAsync(sections.Filter(new LocatorOptions { Has = articleWithEm }), "s2");
        await AssertMatchesAsync(sections.Filter(new LocatorOptions { HasNot = articleWithEm }), "s1", "s3");
        await AssertMatchesAsync(sections.Filter(new LocatorOptions { Has = page.Locator("article").Locator("em") }), "s2");
        await AssertMatchesAsync(
            sections.Filter(new LocatorOptions { Has = page.Locator("article", new LocatorOptions { Has = page.Locator("xpath=//em") }) }), "s2");
        await AssertMatchesAsync(
            sections.Filter(new LocatorOptions { Has = page.Locator("xpath=//article").Filter(new LocatorOptions { HasNot = page.GetByText("em") }) }), "s1", "s3");
    }

    internal static async Task ShadowAsync(IPage page)
    {
        await page.EvaluateAsync<int>(
            "(() => { document.querySelector('.host').attachShadow({ mode: 'open' }).innerHTML = " +
            "'<button data-testid=\"buy\">Buy</button>'; return 1; })()");
        var items = page.Locator("li");
        var noPierce = new LocatorOptions { PierceShadow = false };

        await AssertMatchesAsync(items.Filter(new LocatorOptions { Has = page.Locator("button") }), "open", "light");
        await AssertMatchesAsync(items.Filter(new LocatorOptions { Has = page.Locator("button", noPierce) }), "light");
        await AssertMatchesAsync(items.Filter(new LocatorOptions { HasNot = page.Locator("button") }), "none");
        await AssertMatchesAsync(items.Filter(new LocatorOptions { Has = page.Locator("data-testid=buy") }), "open", "light");
        await AssertMatchesAsync(items.Filter(new LocatorOptions { Has = page.Locator("data-testid=buy", noPierce) }), "light");
    }

    internal static async Task NotFoundMessageAsync(IPage page)
    {
        var none = page.Locator("li").Filter(new LocatorOptions { Has = page.Locator("table").First });

        var ex = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(() => none.TextContentAsync());
        StringAssert.Contains(ex.Message,
            "'li' matched 3 element(s), and .Filter(Has = Locator(\"table\").First) left none.");
        Assert.AreEqual("li", ex.Selector);

        var both = page.Locator("li", new LocatorOptions { HasText = "Apple", HasNot = page.Locator("button") });
        ex = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(() => both.TextContentAsync());
        StringAssert.Contains(ex.Message, ".Filter(HasText = \"Apple\", HasNot = Locator(\"button\")) left none.");
    }

    internal static void ForeignLocators(IPage page, IPage other)
    {
        var elsewhere = other.Locator("button");

        var ex = Assert.ThrowsException<ArgumentException>(
            () => page.Locator("li").Filter(new LocatorOptions { Has = elsewhere }));
        StringAssert.Contains(ex.Message, "LocatorOptions.Has takes a locator from the same page as the locator it filters");
        Assert.ThrowsException<ArgumentException>(() => page.Locator("li", new LocatorOptions { HasNot = elsewhere }));
        Assert.ThrowsException<ArgumentException>(() => page.Locator("ul").Locator("li", new LocatorOptions { Has = elsewhere }));
        Assert.ThrowsException<ArgumentException>(() => page.MainFrame.Locator("li", new LocatorOptions { Has = elsewhere }));

        var notMotus = DispatchProxy.Create<ILocator, NotAMotusLocator>();
        ex = Assert.ThrowsException<ArgumentException>(
            () => page.Locator("li").Filter(new LocatorOptions { HasNot = notMotus }));
        StringAssert.Contains(ex.Message, "LocatorOptions.HasNot takes a locator created by Motus");
    }

    // Resolves the steps with the matches gathered in batches, which pushes the inner matches
    // resolved over the frame through the batches as well.
    internal static async Task BatchedAsync(IPage page)
    {
        var saved = global::Motus.Locator.MaxArgumentsPerCall;
        global::Motus.Locator.MaxArgumentsPerCall = 4;
        try
        {
            var items = page.Locator("i");
            await AssertMatchesAsync(items.Filter(new LocatorOptions { Has = page.Locator("u") }), "0", "2", "4", "6", "8");
            await AssertMatchesAsync(items.Filter(new LocatorOptions { Has = page.Locator("xpath=//u") }), "0", "2", "4", "6", "8");
            await AssertMatchesAsync(items.Filter(new LocatorOptions { HasNot = page.Locator("xpath=//u") }), "1", "3", "5", "7", "9");

            // Three matches fit one call, but the five inner matches after them do not.
            await AssertMatchesAsync(
                page.Locator("i:nth-child(-n+3)").Filter(new LocatorOptions { Has = page.Locator("xpath=//u") }), "0", "2");

            Assert.AreEqual("6 u",
                (await items.Filter(new LocatorOptions { Has = page.Locator("xpath=//u") }).Nth(3).TextContentAsync())?.Trim());
        }
        finally
        {
            global::Motus.Locator.MaxArgumentsPerCall = saved;
        }
    }

    // An ILocator that Motus did not create.
    public class NotAMotusLocator : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new NotSupportedException();
    }
}
