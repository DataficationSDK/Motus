using System.Diagnostics;
using Motus.Abstractions;
using Motus.Assertions;

namespace Motus.Tests.Locator;

/// <summary>
/// Pins that a chained or filtered locator resolves however many elements its base selector
/// matches, and that a script error while its steps run fails at once with the page's message.
/// </summary>
/// <remarks>
/// The steps after the base selector run in the page with every match passed as an argument, and
/// Chromium refuses a call with more than about 118,000 arguments. One test crosses that with a
/// real page. The rest lower the batch size so a handful of elements is passed in several batches,
/// which checks the order, the de-duplication and the not-found message across batch boundaries
/// without building a page that large.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class LocatorLargeMatchSetTests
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

    private static async Task WithBatchesOfAsync(int size, Func<Task> test)
    {
        var saved = global::Motus.Locator.MaxArgumentsPerCall;
        global::Motus.Locator.MaxArgumentsPerCall = size;
        try
        {
            await test();
        }
        finally
        {
            global::Motus.Locator.MaxArgumentsPerCall = saved;
        }
    }

    // Each <b> holds its own position, so an index that lands on the wrong element reads wrong.
    private static string Numbered(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(i => $"<i><b>{i}</b></i>"));

    [TestMethod]
    public async Task MoreMatchesThanOneCallCanTake_StillResolve()
    {
        const int Count = 125_000;
        var page = await ContentAsync("<div id=root></div>");
        await page.EvaluateAsync<int>(
            "(() => { var h = ''; for (var i = 0; i < " + Count + "; i++) h += '<i><b>' + i + '</b></i>'; " +
            "document.getElementById('root').innerHTML = h; " +
            "document.addEventListener('click', function(e) { document.title = 'clicked ' + e.target.textContent; }); " +
            "return document.querySelectorAll('i').length; })()");

        var chained = page.Locator("i").Locator("b");
        Assert.AreEqual(Count, await chained.CountAsync());
        Assert.AreEqual("100000", await chained.Nth(100_000).TextContentAsync());

        var withSeven = Enumerable.Range(0, Count).Count(i => i.ToString().Contains('7'));
        Assert.AreEqual(withSeven, await page.Locator("i", new LocatorOptions { HasText = "7" }).CountAsync());

        await chained.Last.ClickAsync(timeout: 30_000);
        Assert.AreEqual("clicked " + (Count - 1), await page.TitleAsync());

        await Expect.That(chained).ToHaveCountAsync(Count, new AssertionOptions { Timeout = 30_000 });
    }

    [TestMethod]
    public async Task BatchedMatches_KeepTheirOrderAndEveryWayOfReadingAgrees()
    {
        var page = await ContentAsync("<div onclick=\"document.title = 'clicked ' + event.target.textContent\">" + Numbered(10) + "</div>");

        await WithBatchesOfAsync(4, async () =>
        {
            var chained = page.Locator("i").Locator("b");
            var expected = Enumerable.Range(0, 10).Select(i => i.ToString()).ToArray();

            Assert.AreEqual(10, await chained.CountAsync());
            CollectionAssert.AreEqual(expected, (await chained.AllTextContentsAsync()).ToArray());
            CollectionAssert.AreEqual(expected, (await chained.AllInnerTextsAsync()).ToArray());
            Assert.AreEqual(10, (await chained.ElementHandlesAsync()).Count);
            Assert.AreEqual("0", await chained.TextContentAsync());
            Assert.AreEqual("5", await chained.Nth(5).TextContentAsync());
            Assert.AreEqual("9", await chained.Last.TextContentAsync());

            // Eight matches fill two batches exactly, and nine leave one over.
            Assert.AreEqual(8, await page.Locator("i:nth-child(-n+8)").Locator("b").CountAsync());
            Assert.AreEqual(9, await page.Locator("i:nth-child(-n+9)").Locator("b").CountAsync());

            var filtered = page.Locator("i", new LocatorOptions { HasText = "7" });
            Assert.AreEqual(1, await filtered.CountAsync());
            Assert.AreEqual("7", await filtered.TextContentAsync());

            await chained.Nth(6).ClickAsync(timeout: 10_000);
            Assert.AreEqual("clicked 6", await page.TitleAsync());

            await Expect.That(chained).ToHaveCountAsync(10, new AssertionOptions { Timeout = 5_000 });
        });
    }

    [TestMethod]
    public async Task BatchedMatches_CountAnElementUnderSeveralOfThemOnce()
    {
        var page = await ContentAsync(
            "<div class=n><div class=n><div class=n><div class=n><div class=n><div class=n>" +
            "<span>deep</span></div></div></div></div></div><span>shallow</span></div>");

        await WithBatchesOfAsync(4, async () =>
        {
            CollectionAssert.AreEqual(new[] { "deep", "shallow" },
                (await page.Locator(".n").Locator("span").AllTextContentsAsync()).ToArray());
        });
    }

    [TestMethod]
    public async Task BatchedMatches_NotFoundMessageCountsEveryParent()
    {
        var page = await ContentAsync(Numbered(10));

        await WithBatchesOfAsync(4, async () =>
        {
            var ex = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(
                () => page.Locator("i").Locator(".missing").TextContentAsync());
            StringAssert.Contains(ex.Message, "Parent 'i' matched 10 element(s)");
        });
    }

    [TestMethod]
    public async Task ScriptErrorInTheSteps_FailsAtOnceWithThePageMessage()
    {
        var page = await ContentAsync(Numbered(3));
        var invalid = page.Locator("i").Locator("b[");

        var count = await Assert.ThrowsExceptionAsync<MotusException>(() => invalid.CountAsync());
        StringAssert.Contains(count.Message, "SyntaxError");
        StringAssert.Contains(count.Message, "'b[' is not a valid selector");
        StringAssert.Contains(count.Message, "Locator(\"i\").Locator(\"b[\")");

        var elapsed = Stopwatch.StartNew();
        var click = await Assert.ThrowsExceptionAsync<MotusException>(() => invalid.ClickAsync(timeout: 10_000));
        Assert.IsTrue(elapsed.ElapsedMilliseconds < 5_000, $"The click failed after {elapsed.ElapsedMilliseconds}ms.");
        StringAssert.Contains(click.Message, "SyntaxError");

        // A failure is not absence, so a wait for the element to go away does not pass on it.
        await Assert.ThrowsExceptionAsync<MotusException>(
            () => invalid.WaitForAsync(ElementState.Detached, timeout: 10_000));

        await Assert.ThrowsExceptionAsync<MotusException>(
            () => Expect.That(invalid).ToHaveCountAsync(3, new AssertionOptions { Timeout = 10_000 }));
    }
}
