using Motus.Abstractions;

namespace Motus.Tests.Locator;

/// <summary>
/// Pins what a <c>text=</c> selector matches on plain HTML, and that it matches exactly what
/// <see cref="IPage.GetByText"/> does: the unquoted form like <c>GetByText(text)</c> and the
/// quoted form like <c>GetByText(text, exact: true)</c>.
/// </summary>
/// <remarks>
/// Each element carries an id that the assertions read back, so a selector that matches the wrong
/// element gives a wrong answer rather than a right count by accident. The click tests read
/// <c>document.title</c>, which only the intended element's handler sets, because an action on an
/// ancestor of the element also returns normally.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class TextSelectorTests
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
        await _page!.SetContentAsync(html);
        return _page;
    }

    private static async Task<string[]> IdsAsync(ILocator locator)
    {
        var count = await locator.CountAsync();
        var ids = new string[count];
        for (var i = 0; i < count; i++)
            ids[i] = await locator.Nth(i).GetAttributeAsync("id") ?? "";
        return ids;
    }

    private const string ClickPage = """
        <body onclick="document.title='page'">
        <h1>Settings</h1>
        <p style="height:300px">Some text.</p>
        <button onclick="event.stopPropagation(); document.title='button'">Turn on debugging</button>
        <div style="padding:40px 400px 40px 0"><button onclick="event.stopPropagation(); document.title='save'">Save</button></div>
        </body>
        """;

    // --- Acting on the element that holds the text ---

    [TestMethod]
    public async Task Unquoted_ClicksTheElementHoldingTheText_NotThePage()
    {
        var page = await ContentAsync(ClickPage);
        var loose = page.Locator("text=Turn on debugging");

        Assert.AreEqual(1, await loose.CountAsync());
        Assert.AreEqual("BUTTON", await loose.EvaluateAsync<string>("function() { return this.tagName; }"));

        await loose.ClickAsync();

        Assert.AreEqual("button", await page.TitleAsync());
    }

    [TestMethod]
    public async Task Quoted_ClicksTheElementHoldingTheText_NotItsWrapper()
    {
        var page = await ContentAsync(ClickPage);
        var exact = page.Locator("text=\"Save\"");

        Assert.AreEqual(1, await exact.CountAsync());
        Assert.AreEqual("BUTTON", await exact.EvaluateAsync<string>("function() { return this.tagName; }"));

        await exact.ClickAsync();

        Assert.AreEqual("save", await page.TitleAsync());
    }

    // --- Which element matches ---

    [TestMethod]
    public async Task MatchesTheInnermostElement_AtEveryDepth()
    {
        var page = await ContentAsync("""
            <div id=outer><section id=mid><h1 id=deep>Dashboard</h1></section></div>
            <span id=shallow>Dashboard</span>
            <ul id=list><li id=item><a id=link href="#">Dashboard</a></li></ul>
            """);

        CollectionAssert.AreEqual(new[] { "deep", "shallow", "link" }, await IdsAsync(page.Locator("text=Dashboard")));
        CollectionAssert.AreEqual(new[] { "deep", "shallow", "link" }, await IdsAsync(page.Locator("text=\"Dashboard\"")));
    }

    [TestMethod]
    public async Task TextSplitAcrossChildren_MatchesTheElementHoldingAllOfIt()
    {
        var page = await ContentAsync("""
            <div id=wrap><p id=p>Hello <b id=b>World</b></p></div>
            """);

        CollectionAssert.AreEqual(new[] { "p" }, await IdsAsync(page.Locator("text=Hello World")));
        CollectionAssert.AreEqual(new[] { "p" }, await IdsAsync(page.Locator("text=\"Hello World\"")));
        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=World")));
        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=\"World\"")));
    }

    [TestMethod]
    public async Task ValueButtons_MatchByTheirValue()
    {
        var page = await ContentAsync("""
            <form id=f>
              <input id=submit type=submit value="Send it">
              <input id=reset type=reset value="Start over">
              <input id=plain type=button value="Send it">
              <input id=field type=text value="Send it">
            </form>
            """);

        CollectionAssert.AreEqual(new[] { "submit", "plain" }, await IdsAsync(page.Locator("text=send it")));
        CollectionAssert.AreEqual(new[] { "reset" }, await IdsAsync(page.Locator("text=\"Start over\"")));
    }

    [TestMethod]
    public async Task TextInHeadScriptAndStyle_IsNotMatched()
    {
        var page = await ContentAsync("""
            <head><title>Invoices</title><style>.Invoices { color: red }</style></head>
            <body>
            <script>var heading = "Invoices";</script>
            <noscript>Invoices</noscript>
            <h2 id=h>Invoices</h2>
            </body>
            """);

        CollectionAssert.AreEqual(new[] { "h" }, await IdsAsync(page.Locator("text=Invoices")));
        CollectionAssert.AreEqual(new[] { "h" }, await IdsAsync(page.Locator("text=\"Invoices\"")));
    }

    [TestMethod]
    public async Task CountsOnlyTheElementsHoldingTheText()
    {
        var page = await ContentAsync(ClickPage);

        // Before the innermost rule these counted html, body and the button, and the div and the
        // button.
        Assert.AreEqual(1, await page.Locator("text=Turn on debugging").CountAsync());
        Assert.AreEqual(1, await page.Locator("text=\"Save\"").CountAsync());
    }

    // --- Matching rule ---

    [TestMethod]
    public async Task Unquoted_IsCaseInsensitiveSubstring_Quoted_IsWholeTextCaseSensitive()
    {
        var page = await ContentAsync("""
            <span id=a>Sign in</span>
            <span id=b>Sign in with   SSO</span>
            <span id=c>  sign IN  </span>
            """);

        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, await IdsAsync(page.Locator("text=sign in")));
        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=in with sso")));
        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=in  with\tsso")));

        CollectionAssert.AreEqual(new[] { "a" }, await IdsAsync(page.Locator("text=\"Sign in\"")));
        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=\"Sign in with SSO\"")));
        CollectionAssert.AreEqual(new[] { "c" }, await IdsAsync(page.Locator("text=\"sign IN\"")));
        CollectionAssert.AreEqual(new[] { "c" }, await IdsAsync(page.Locator("text=\"  sign   IN \"")));
        Assert.AreEqual(0, await page.Locator("text=\"Sign\"").CountAsync());
    }

    /// <summary>
    /// The two forms of <c>text=</c> resolve to the same elements as the two forms of
    /// <see cref="IPage.GetByText"/>, so a selector and a factory call written for the same text
    /// can never disagree.
    /// </summary>
    [TestMethod]
    public async Task ResolvesExactlyLikeGetByText()
    {
        var page = await ContentAsync("""
            <title>Save</title>
            <div id=d><span id=s>Save</span></div>
            <button id=b1>save changes</button>
            <button id=b2>Save <i id=i>all</i></button>
            <input id=v type=submit value="SAVE">
            <p id=p>Unsaved   work</p>
            <script>var label = "Save";</script>
            """);

        foreach (var text in new[] { "Save", "save", "SAVE", "Save all", "saved", "Unsaved work", "all", "nothing here" })
        {
            CollectionAssert.AreEqual(
                await IdsAsync(page.GetByText(text)),
                await IdsAsync(page.Locator("text=" + text)),
                $"text={text}");
            CollectionAssert.AreEqual(
                await IdsAsync(page.GetByText(text, exact: true)),
                await IdsAsync(page.Locator("text=\"" + text + "\"")),
                $"text=\"{text}\"");
        }
    }

    [TestMethod]
    public async Task TextWithQuotesBracketsAndBackslashes()
    {
        const string Awkward = """Say "hi" [now] \ 'ok'""";

        var page = await ContentAsync("""
            <div id=wrap><button id=b>Say "hi" [now] \ 'ok'</button></div>
            <span id=q>"Quoted"</span>
            """);

        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=" + Awkward)));
        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=\"" + Awkward + "\"")));
        CollectionAssert.AreEqual(new[] { "b" }, await IdsAsync(page.Locator("text=[now] \\")));

        // The quoted form takes everything between its outer quotes literally, quotes included.
        CollectionAssert.AreEqual(new[] { "q" }, await IdsAsync(page.Locator("text=\"\"Quoted\"\"")));
        CollectionAssert.AreEqual(new[] { "q" }, await IdsAsync(page.Locator("text=Quoted\"")));
        Assert.AreEqual(0, await page.Locator("text=\"Quoted\"").CountAsync());
    }

    [TestMethod]
    public async Task EmptyText_MatchesNothing()
    {
        var page = await ContentAsync("""<div id=d><span id=s></span><br id=br><img id=img src="data:,"></div>""");

        Assert.AreEqual(0, await page.Locator("text=").CountAsync());
        Assert.AreEqual(0, await page.Locator("text=   ").CountAsync());
        Assert.AreEqual(0, await page.Locator("text=\"\"").CountAsync());
        Assert.AreEqual(0, await page.Locator("text=\"  \"").CountAsync());
    }

    // --- Shadow DOM ---

    [TestMethod]
    public async Task OpenShadowRoots_AreSearchedOnlyWhenPiercing()
    {
        var page = await ContentAsync("""
            <div id=host></div>
            <span id=light>Outside</span>
            <script>
              document.getElementById('host').attachShadow({mode:'open'}).innerHTML =
                '<div id=wrap><span id=inner>Inside</span></div><span id=both>Outside</span>';
            </script>
            """);

        CollectionAssert.AreEqual(new[] { "inner" }, await IdsAsync(page.Locator("text=Inside")));
        CollectionAssert.AreEqual(new[] { "inner" }, await IdsAsync(page.Locator("text=\"Inside\"")));

        var flat = new LocatorOptions { PierceShadow = false };
        Assert.AreEqual(0, await page.Locator("text=Inside", flat).CountAsync());
        Assert.AreEqual(0, await page.Locator("text=\"Inside\"", flat).CountAsync());
        CollectionAssert.AreEqual(new[] { "light" }, await IdsAsync(page.Locator("text=Outside", flat)));
        CollectionAssert.AreEqual(new[] { "both", "light" }, (await IdsAsync(page.Locator("text=Outside"))).Order().ToArray());
    }

    // --- Generating a selector ---

    private async Task<IElementHandle> HandleAsync(string id)
        => await _page!.Locator("#" + id).ElementHandleAsync();

    private async Task<string?> GenerateAsync(string id)
        => await new TextSelectorStrategy().GenerateSelector(await HandleAsync(id));

    private async Task<string[]> ResolveIdsAsync(string selector)
    {
        var handles = await new TextSelectorStrategy().ResolveAsync(selector, _page!.MainFrame);
        var ids = new string[handles.Count];
        for (var i = 0; i < handles.Count; i++)
            ids[i] = await handles[i].GetAttributeAsync("id") ?? "";
        return ids;
    }

    /// <summary>
    /// A generated selector resolves to the element it was generated from, and to nothing else.
    /// An element whose text sits in a child is not what a text selector finds, so it gets none.
    /// </summary>
    [TestMethod]
    public async Task GenerateSelector_ResolvesToTheElementItWasGeneratedFrom()
    {
        await ContentAsync("""
            <div id=d><span id=s>Save</span></div>
            <p id=p>Hello <b id=b>World</b></p>
            <input id=v type=submit value="Send it">
            <div id=empty></div>
            """);

        Assert.IsNull(await GenerateAsync("d"));
        Assert.AreEqual("text=Save", await GenerateAsync("s"));
        Assert.AreEqual("text=Hello World", await GenerateAsync("p"));
        Assert.AreEqual("text=World", await GenerateAsync("b"));
        Assert.AreEqual("text=Send it", await GenerateAsync("v"));
        Assert.IsNull(await GenerateAsync("empty"));

        foreach (var id in new[] { "s", "p", "b", "v" })
            CollectionAssert.AreEqual(new[] { id }, await ResolveIdsAsync((await GenerateAsync(id))!), id);
    }

    /// <summary>
    /// The loose form is generated when it finds only the element; when other elements hold the
    /// same text in another case or as part of a longer text, the quoted form is generated instead.
    /// </summary>
    [TestMethod]
    public async Task GenerateSelector_QuotesTheTextWhenTheLooseFormIsAmbiguous()
    {
        await ContentAsync("""
            <button id=save>Save</button>
            <button id=all>Save all</button>
            <span id=upper>SAVE ALL</span>
            <span id=spaced>   Sign
                 in  </span>
            <span id=quoted>"Quoted"</span>
            <span id=twin1>Twin</span><span id=twin2>Twin</span>
            """);

        Assert.AreEqual("text=\"Save\"", await GenerateAsync("save"));
        Assert.AreEqual("text=\"Save all\"", await GenerateAsync("all"));
        Assert.AreEqual("text=\"SAVE ALL\"", await GenerateAsync("upper"));
        Assert.AreEqual("text=Sign in", await GenerateAsync("spaced"));
        Assert.AreEqual("text=\"\"Quoted\"\"", await GenerateAsync("quoted"));
        Assert.IsNull(await GenerateAsync("twin1"));

        foreach (var id in new[] { "save", "all", "upper", "spaced", "quoted" })
            CollectionAssert.AreEqual(new[] { id }, await ResolveIdsAsync((await GenerateAsync(id))!), id);
    }

    [TestMethod]
    public async Task GenerateSelector_SkipsLongText()
    {
        await ContentAsync($"<p id=long>{new string('x', 101)}</p><p id=edge>{new string('y', 100)}</p>");

        Assert.IsNull(await GenerateAsync("long"));
        Assert.AreEqual("text=" + new string('y', 100), await GenerateAsync("edge"));
    }
}
