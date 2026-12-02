using System.Diagnostics;
using Motus.Abstractions;
using Motus.Assertions;

namespace Motus.Tests.Locator;

/// <summary>
/// Pins that an index or a filter in a chained locator applies to the matches at the point in the
/// chain where it was written, and that every way of reading a locator agrees on what it matches.
/// </summary>
/// <remarks>
/// Each fixture repeats the same markup with a different marker per copy, so a locator that lands on
/// the wrong copy gives a wrong answer rather than a right one by accident. The count, the texts and
/// the handles are read alongside the single-element answer, because those used to resolve through
/// a path of their own and could disagree with what an action reached.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class LocatorChainIntegrationTests
{
    private static IBrowser? s_browser;
    private IPage? _page;

    private const string Cells = """
        <div class="cell"><button onclick="document.title='run 0'">Run</button><span>a0</span><span>a1</span></div>
        <div class="cell"><button onclick="document.title='run 1'">Run</button><span>b0</span><span>b1</span></div>
        <div class="cell"><button onclick="document.title='run 2'">Run</button><span>c0</span><span>c1</span></div>
        <ul><li>one</li><li>two</li><li>three</li></ul>
        """;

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

    // Reads a locator every way it can be read and checks the answers agree: the count, the texts
    // and the handles describe the same elements, and the single-element answer is the first of them.
    private static async Task<string[]> TextsAsync(ILocator locator)
    {
        var count = await locator.CountAsync();
        var texts = (await locator.AllTextContentsAsync()).ToArray();
        var innerTexts = await locator.AllInnerTextsAsync();
        var handles = await locator.ElementHandlesAsync();

        Assert.AreEqual(count, texts.Length, "CountAsync and AllTextContentsAsync disagree.");
        Assert.AreEqual(count, innerTexts.Count, "CountAsync and AllInnerTextsAsync disagree.");
        Assert.AreEqual(count, handles.Count, "CountAsync and ElementHandlesAsync disagree.");

        if (count > 0)
            Assert.AreEqual(texts[0], await locator.TextContentAsync(),
                "The single-element answer is not the first of the matches.");
        else
            await Assert.ThrowsExceptionAsync<ElementNotFoundException>(() => locator.TextContentAsync());

        return texts;
    }

    // --- The cases from the issue ---

    [TestMethod]
    public async Task IndexBeforeChild_ActsOnTheChildOfThatParent()
    {
        var page = await ContentAsync(Cells);

        var second = page.Locator(".cell").Nth(1).Locator("button");
        Assert.AreEqual(1, await second.CountAsync());

        await second.ClickAsync(5_000);
        Assert.AreEqual("run 1", await page.TitleAsync());

        CollectionAssert.AreEqual(new[] { "b0", "b1" }, await TextsAsync(page.Locator(".cell").Nth(1).Locator("span")));
    }

    [TestMethod]
    public async Task IndexAfterChild_CountsOverEveryChildOfEveryParent()
    {
        var page = await ContentAsync(Cells);

        Assert.AreEqual("two", await page.Locator("ul").Locator("li").Nth(1).TextContentAsync(3_000));
        Assert.AreEqual("b1", await page.Locator(".cell").Locator("span").Nth(3).TextContentAsync(3_000));
        Assert.AreEqual("b1", await page.Locator(".cell span").Nth(3).TextContentAsync(3_000));

        CollectionAssert.AreEqual(new[] { "b1" }, await TextsAsync(page.Locator(".cell").Locator("span").Nth(3)));
        CollectionAssert.AreEqual(new[] { "c1" }, await TextsAsync(page.Locator(".cell").Locator("span").Last));
    }

    [TestMethod]
    public async Task IndexOnBothSidesOfAChild_EachAppliesWhereItWasWritten()
    {
        var page = await ContentAsync(Cells);

        Assert.AreEqual("c0", await page.Locator(".cell").Last.Locator("span").First.TextContentAsync());
        Assert.AreEqual("b1", await page.Locator(".cell").Nth(1).Locator("span").Nth(1).TextContentAsync());
        Assert.AreEqual("a1", await page.Locator(".cell").First.Locator("span").Last.TextContentAsync());

        CollectionAssert.AreEqual(new[] { "c0" }, await TextsAsync(page.Locator(".cell").Last.Locator("span").First));
    }

    [TestMethod]
    public async Task FilterBeforeAChild_FiltersTheParents()
    {
        var page = await ContentAsync(Cells);

        await page.Locator(".cell", new LocatorOptions { HasText = "b0" }).Locator("button").ClickAsync(5_000);
        Assert.AreEqual("run 1", await page.TitleAsync());

        CollectionAssert.AreEqual(new[] { "b0", "b1" },
            await TextsAsync(page.Locator(".cell", new LocatorOptions { HasText = "b0" }).Locator("span")));
        CollectionAssert.AreEqual(new[] { "c0", "c1" },
            await TextsAsync(page.Locator(".cell").Filter(new LocatorOptions { HasText = "c1" }).Locator("span")));
    }

    [TestMethod]
    public async Task FilterAfterAChild_FiltersTheChildren()
    {
        var page = await ContentAsync(Cells);

        CollectionAssert.AreEqual(new[] { "a1", "b1", "c1" },
            await TextsAsync(page.Locator(".cell").Locator("span", new LocatorOptions { HasText = "1" })));
        CollectionAssert.AreEqual(new[] { "b0", "b1" },
            await TextsAsync(page.Locator(".cell").Locator("span").Filter(new LocatorOptions { HasText = "b" })));

        // The filter applies before the index written after it, and after the index written before it.
        Assert.AreEqual("b1", await page.Locator(".cell").Locator("span").Filter(new LocatorOptions { HasText = "1" }).Nth(1).TextContentAsync());
        CollectionAssert.AreEqual(Array.Empty<string>(),
            await TextsAsync(page.Locator(".cell").Locator("span").Nth(1).Filter(new LocatorOptions { HasText = "b" })));
    }

    [TestMethod]
    public async Task IndexAndFilterOnAPlainLocator_CountWhatAnActionWouldReach()
    {
        var page = await ContentAsync(Cells);

        CollectionAssert.AreEqual(new[] { "Runb0b1" }, await TextsAsync(page.Locator(".cell").Nth(1)));
        CollectionAssert.AreEqual(new[] { "Runc0c1" }, await TextsAsync(page.Locator(".cell").Last));
        CollectionAssert.AreEqual(new[] { "Runb0b1" },
            await TextsAsync(page.Locator(".cell", new LocatorOptions { HasText = "b0" })));
        CollectionAssert.AreEqual(new[] { "b1" },
            await TextsAsync(page.Locator("span").Filter(new LocatorOptions { HasText = "b" }).Last));

        // Two filters both apply.
        CollectionAssert.AreEqual(new[] { "b1" },
            await TextsAsync(page.Locator("span", new LocatorOptions { HasText = "b" }).Filter(new LocatorOptions { HasText = "1" })));

        // A second index applies to what the first one left.
        CollectionAssert.AreEqual(new[] { "two" }, await TextsAsync(page.Locator("li").Nth(1).First));
        CollectionAssert.AreEqual(Array.Empty<string>(), await TextsAsync(page.Locator("li").First.Nth(1)));
    }

    [TestMethod]
    public async Task OutOfRangeIndexes_MatchNothing()
    {
        var page = await ContentAsync(Cells);

        CollectionAssert.AreEqual(Array.Empty<string>(), await TextsAsync(page.Locator(".cell").Nth(3).Locator("button")));
        CollectionAssert.AreEqual(Array.Empty<string>(), await TextsAsync(page.Locator(".cell").Locator("span").Nth(6)));
        CollectionAssert.AreEqual(Array.Empty<string>(), await TextsAsync(page.Locator(".cell").Nth(1).Locator("button").Nth(1)));
        CollectionAssert.AreEqual(Array.Empty<string>(), await TextsAsync(page.Locator("li").Nth(-2)));
        CollectionAssert.AreEqual(Array.Empty<string>(), await TextsAsync(page.Locator(".missing").Last.Locator("span")));

        Assert.AreEqual("three", await page.Locator("li").Nth(-1).TextContentAsync());
    }

    [TestMethod]
    public async Task SeveralChildrenWithIndexesBetween_ScopeEachLevel()
    {
        var page = await ContentAsync("""
            <table>
              <tbody>
                <tr><td>r0c0</td><td>r0c1</td><td><a href="#0">r0 link</a></td></tr>
                <tr><td>r1c0</td><td>r1c1</td><td><a href="#1">r1 link</a></td></tr>
              </tbody>
            </table>
            <table>
              <tbody>
                <tr><td>s0c0</td><td>s0c1</td><td><a href="#2">s0 link</a></td></tr>
                <tr><td>s1c0</td><td>s1c1</td><td><a href="#3">s1 link</a></td></tr>
              </tbody>
            </table>
            """);

        var table = page.Locator("table");
        Assert.AreEqual("s1c1", await table.Nth(1).Locator("tr").Nth(1).Locator("td").Nth(1).TextContentAsync());
        Assert.AreEqual("r1c0", await table.Locator("tr").Nth(1).Locator("td").First.TextContentAsync());
        Assert.AreEqual("s0c1", await table.Locator("tr").Nth(2).Locator("td").Nth(1).TextContentAsync());
        Assert.AreEqual("#3", await table.Last.Locator("tbody").Locator("tr").Last.Locator("td").Last.Locator("a").GetAttributeAsync("href"));

        CollectionAssert.AreEqual(new[] { "r1c1", "s1c1" },
            await TextsAsync(table.Locator("tr").Filter(new LocatorOptions { HasText = "1c0" }).Locator("td").Filter(new LocatorOptions { HasText = "c1" })));
        CollectionAssert.AreEqual(new[] { "r0 link", "s0 link" },
            await TextsAsync(table.Locator("tbody").Locator("tr").Locator("a").Filter(new LocatorOptions { HasText = "0" })));
    }

    // --- Parent navigation ---

    [TestMethod]
    public async Task ParentSteps_WalkFromTheMatchesWrittenBeforeThem()
    {
        var page = await ContentAsync(Cells);

        // Spans share their cells, so the walk up lands on each cell once.
        CollectionAssert.AreEqual(new[] { "Runa0a1", "Runb0b1", "Runc0c1" }, await TextsAsync(page.Locator("span").Locator("..")));
        CollectionAssert.AreEqual(new[] { "Runb0b1" }, await TextsAsync(page.Locator("span").Nth(3).Locator("..")));
        CollectionAssert.AreEqual(new[] { "Runc0c1" }, await TextsAsync(page.Locator("span").Locator("..").Nth(2)));
        CollectionAssert.AreEqual(new[] { "Runa0a1" }, await TextsAsync(page.Locator("span").First.Locator("..")));

        await page.Locator("span").Locator("..").Locator("button").Nth(1).ClickAsync(5_000);
        Assert.AreEqual("run 1", await page.TitleAsync());

        await page.Locator("span", new LocatorOptions { HasText = "c1" }).Locator("../button").ClickAsync(5_000);
        Assert.AreEqual("run 2", await page.TitleAsync());
    }

    [TestMethod]
    public async Task ParentStepAfterAChild_WalksUpFromTheChildren()
    {
        var page = await ContentAsync(Cells);

        CollectionAssert.AreEqual(new[] { "Runa0a1", "Runb0b1", "Runc0c1" }, await TextsAsync(page.Locator(".cell").Locator("span").Locator("..")));
        CollectionAssert.AreEqual(new[] { "Runb0b1" }, await TextsAsync(page.Locator("body").Locator("span").Nth(2).Locator("..")));

        await page.Locator("body").Locator("span", new LocatorOptions { HasText = "c0" }).Locator("..").Locator("button").ClickAsync(5_000);
        Assert.AreEqual("run 2", await page.TitleAsync());
    }

    // --- Order and de-duplication ---

    /// <summary>
    /// A parent nested inside another parent matched by the same selector contributes nothing new,
    /// and the descendants come back in the order their parents were matched in.
    /// </summary>
    [TestMethod]
    public async Task NestedParents_CountEachDescendantOnce()
    {
        var page = await ContentAsync("""
            <div class="n" id="outer"><div class="n" id="inner"><span>x</span></div><span>y</span></div>
            """);

        CollectionAssert.AreEqual(new[] { "x", "y" }, await TextsAsync(page.Locator(".n").Locator("span")));
        Assert.AreEqual("y", await page.Locator(".n").Locator("span").Nth(1).TextContentAsync());
        CollectionAssert.AreEqual(new[] { "x" }, await TextsAsync(page.Locator(".n").Last.Locator("span")));
    }

    // --- Frames and shadow DOM ---

    [TestMethod]
    public async Task FrameRootedChain_ResolvesInsideTheFrame()
    {
        var page = await ContentAsync(Cells + """<iframe srcdoc="<p>frame</p>"></iframe>""");

        IFrame? frame = null;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (frame is null && DateTime.UtcNow < deadline)
        {
            frame = page.Frames.FirstOrDefault(f => f != page.MainFrame);
            if (frame is null)
                await Task.Delay(100);
        }
        Assert.IsNotNull(frame, "The frame never attached.");

        await frame.SetContentAsync(Cells.Replace("run ", "frame run ").Replace(">b", ">fb"));

        CollectionAssert.AreEqual(new[] { "fb0", "fb1" }, await TextsAsync(frame.Locator(".cell").Nth(1).Locator("span")));
        Assert.AreEqual("c0", await frame.Locator(".cell").Last.Locator("span").First.TextContentAsync());

        await frame.Locator(".cell").Nth(1).Locator("button").ClickAsync(5_000);
        Assert.AreEqual("frame run 1", await frame.EvaluateAsync<string>("document.title"));
        Assert.AreEqual("", await page.TitleAsync(), "The click reached the page instead of the frame.");
    }

    [TestMethod]
    public async Task ShadowDom_ChainedIndexesPierceShadowRoots()
    {
        // A chained query walks the shadow roots of the elements under each match, so each shadow
        // host sits inside the element the chain starts from.
        var page = await ContentAsync("""
            <div class="wrap"><div class="host" data-name="first"></div></div>
            <div class="wrap"><div class="host" data-name="second"></div></div>
            <script>
              for (const host of document.querySelectorAll('.host')) {
                const root = host.attachShadow({ mode: 'open' });
                root.innerHTML = '<ul><li class="item">' + host.dataset.name + ' 0</li><li class="item">' + host.dataset.name + ' 1</li></ul>';
              }
            </script>
            """);

        CollectionAssert.AreEqual(new[] { "second 0", "second 1" }, await TextsAsync(page.Locator(".wrap").Nth(1).Locator(".item")));
        Assert.AreEqual("second 1", await page.Locator(".wrap").Locator(".item").Nth(3).TextContentAsync());
        Assert.AreEqual("first 1", await page.Locator(".wrap").First.Locator("ul").Locator(".item").Last.TextContentAsync());
        Assert.AreEqual("second 0", await page.Locator(".item").Nth(2).TextContentAsync());

        // Not piercing shadow roots for the chained query finds nothing under the wrappers, and the
        // setting written on that query leaves the wrappers themselves found.
        CollectionAssert.AreEqual(Array.Empty<string>(),
            await TextsAsync(page.Locator(".wrap").Locator(".item", new LocatorOptions { PierceShadow = false })));
        CollectionAssert.AreEqual(new[] { "second 0", "second 1" },
            await TextsAsync(page.Locator(".wrap", new LocatorOptions { PierceShadow = false }).Last.Locator(".item", new LocatorOptions { PierceShadow = true })));
    }

    // --- Actions, assertions, timeouts and messages ---

    [TestMethod]
    public async Task ActionsThroughAnIndexedChain_ReachTheRightElement()
    {
        var page = await ContentAsync("""
            <form class="row"><input name="v" value="r0"><input type="checkbox"></form>
            <form class="row"><input name="v" value="r1"><input type="checkbox"></form>
            <form class="row"><input name="v" value="r2"><input type="checkbox"></form>
            """);

        await page.Locator(".row").Nth(1).Locator("input[name=v]").FillAsync("changed", 5_000);
        await page.Locator(".row").Last.Locator("input[type=checkbox]").CheckAsync(5_000);

        var values = await page.EvaluateAsync<string>(
            "Array.from(document.querySelectorAll('input[name=v]')).map(i => i.value).join(',')");
        Assert.AreEqual("r0,changed,r2", values);
        var checkedBoxes = await page.EvaluateAsync<string>(
            "Array.from(document.querySelectorAll('input[type=checkbox]')).map(i => i.checked).join(',')");
        Assert.AreEqual("false,false,true", checkedBoxes);

        Assert.AreEqual("changed", await page.Locator(".row").Locator("input[name=v]").Nth(1).InputValueAsync());
    }

    [TestMethod]
    public async Task Assertions_SeeTheSameElementsAsActions()
    {
        var page = await ContentAsync(Cells);
        var options = new AssertionOptions { Timeout = 5_000 };

        await Expect.That(page.Locator(".cell").Nth(1).Locator("span")).ToHaveCountAsync(2, options);
        await Expect.That(page.Locator(".cell").Locator("span").Nth(1)).ToHaveCountAsync(1, options);
        await Expect.That(page.Locator(".cell").Nth(1)).ToHaveCountAsync(1, options);
        await Expect.That(page.Locator(".cell").Last.Locator("span").First).ToHaveTextAsync("c0", options);
        await Expect.That(page.Locator(".cell", new LocatorOptions { HasText = "b0" }).Locator("span").Last).ToHaveTextAsync("b1", options);
        await Expect.That(page.Locator(".cell").Nth(3).Locator("button")).ToBeDetachedAsync(options);
        await Expect.That(page.Locator(".cell").Nth(2).Locator("button")).ToBeAttachedAsync(options);
    }

    [TestMethod]
    public async Task Timeout_CarriesThroughTheChain()
    {
        var page = await ContentAsync(Cells);

        var locator = page.Locator(".cell", new LocatorOptions { Timeout = 500 }).Nth(5).Locator("button");
        var elapsed = Stopwatch.StartNew();
        var ex = await Assert.ThrowsExceptionAsync<ActionTimeoutException>(() => locator.ClickAsync());

        Assert.IsTrue(elapsed.ElapsedMilliseconds < 5_000, $"The click waited {elapsed.ElapsedMilliseconds}ms.");
        Assert.AreEqual(".cell", ex.Selector);
        StringAssert.Contains(ex.Message, "Nth(5)");
    }

    [TestMethod]
    public async Task NotFoundMessages_SayWhereTheChainCameUpEmpty()
    {
        var page = await ContentAsync(Cells);

        var noParent = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(
            () => page.Locator(".missing").Locator("span").TextContentAsync());
        StringAssert.Contains(noParent.Message, "No element matches parent selector '.missing'");
        StringAssert.Contains(noParent.Message, "No descendant query was attempted for 'span'");

        var portal = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(
            () => page.Locator(".cell").Locator(".portal").TextContentAsync());
        StringAssert.Contains(portal.Message, "Parent '.cell' matched 3 element(s)");
        StringAssert.Contains(portal.Message, "portal");

        var indexed = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(
            () => page.Locator(".cell").Nth(1).Locator(".portal").TextContentAsync());
        StringAssert.Contains(indexed.Message, "matched 1 element(s)");
        StringAssert.Contains(indexed.Message, "'.portal'");

        var outOfRange = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(
            () => page.Locator(".cell").Locator("span").Nth(6).TextContentAsync());
        StringAssert.Contains(outOfRange.Message, "Nth(6)");
        StringAssert.Contains(outOfRange.Message, "6 element(s)");
        Assert.AreEqual(".cell", outOfRange.Selector);

        var plain = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(
            () => page.Locator(".missing").Nth(1).TextContentAsync());
        Assert.AreEqual("No element found for selector: .missing", plain.Message);
    }

    [TestMethod]
    public async Task ChainedSelectorForAnotherStrategy_IsRefusedAtOnce()
    {
        var page = await ContentAsync(Cells);
        var locator = page.Locator(".cell").Nth(1).Locator("text=Run");

        var elapsed = Stopwatch.StartNew();
        var click = await Assert.ThrowsExceptionAsync<NotSupportedException>(() => locator.ClickAsync());

        Assert.IsTrue(elapsed.ElapsedMilliseconds < 5_000, $"The click waited {elapsed.ElapsedMilliseconds}ms.");
        StringAssert.Contains(click.Message, "'text=Run'");
        StringAssert.Contains(click.Message, "Locator(\".cell\").Nth(1).Locator(\"text=Run\")");
        StringAssert.Contains(click.Message, "'text' selector");
        StringAssert.Contains(click.Message, "HasText");

        // A selector the page cannot run says nothing about whether the element is there, so the
        // reads that take absence for an answer must not take this for one.
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => locator.CountAsync());
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => locator.IsVisibleAsync());
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => locator.WaitForAsync(ElementState.Hidden));
        await Assert.ThrowsExceptionAsync<NotSupportedException>(() => locator.WaitForAsync(ElementState.Detached));
        await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => Expect.That(locator).Not.ToBeVisibleAsync(new AssertionOptions { Timeout = 5_000 }));
        await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => Expect.That(locator).ToHaveCountAsync(0, new AssertionOptions { Timeout = 5_000 }));

        // The steps written after it do not hide it, and the text hint is for text alone.
        var xpath = await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => page.Locator(".cell").Locator("xpath=//button").First.Locator("..").CountAsync());
        StringAssert.Contains(xpath.Message, "'xpath=//button'");
        StringAssert.Contains(xpath.Message, "'xpath' selector");
        Assert.IsFalse(xpath.Message.Contains("HasText"), xpath.Message);

        var afterParent = await Assert.ThrowsExceptionAsync<NotSupportedException>(
            () => page.Locator("span").First.Locator("../text=Run").CountAsync());
        StringAssert.Contains(afterParent.Message, "'text=Run'");

        // What the message points to works.
        await page.Locator(".cell").Nth(1).Locator("button", new LocatorOptions { HasText = "Run" }).ClickAsync();
        Assert.AreEqual("run 1", await page.TitleAsync());
    }

    [TestMethod]
    public async Task ChainedCssPrefix_IsPlainCss()
    {
        var page = await ContentAsync(Cells);

        Assert.AreEqual(6, await page.Locator(".cell").Locator("css=span").CountAsync());
        Assert.AreEqual("b1", await page.Locator(".cell").Nth(1).Locator("css=span").Last.TextContentAsync());
        Assert.AreEqual("c0", await page.Locator("li").First.Locator("../../css=.cell").Last.Locator("css=span").First.TextContentAsync());
    }

    [TestMethod]
    public async Task WaitFor_ThatRunsOutOfTime_ThrowsAWaitTimeout()
    {
        var page = await ContentAsync(Cells);

        var missing = await Assert.ThrowsExceptionAsync<WaitTimeoutException>(
            () => page.Locator(".missing").WaitForAsync(ElementState.Visible, 400));
        Assert.AreEqual("WaitForAsync('Visible') timed out for selector '.missing'.", missing.Message);
        Assert.AreEqual("Visible", missing.Condition);
        Assert.AreEqual(TimeSpan.FromMilliseconds(400), missing.TimeoutDuration);

        var chained = await Assert.ThrowsExceptionAsync<WaitTimeoutException>(
            () => page.Locator(".cell").Nth(5).Locator("button").WaitForAsync(ElementState.Attached, 400));
        Assert.AreEqual(
            "WaitForAsync('Attached') timed out for Locator(\".cell\").Nth(5).Locator(\"button\").",
            chained.Message);

        // The same for the states an element that stays put never reaches.
        await Assert.ThrowsExceptionAsync<WaitTimeoutException>(
            () => page.Locator(".cell").First.WaitForAsync(ElementState.Hidden, 400));
        await Assert.ThrowsExceptionAsync<WaitTimeoutException>(
            () => page.Locator(".cell").First.Locator("button").WaitForAsync(ElementState.Detached, 400));

        // A default timeout set on the locator is the one that runs out.
        var byDefault = await Assert.ThrowsExceptionAsync<WaitTimeoutException>(
            () => page.Locator(".missing", new LocatorOptions { Timeout = 400 }).WaitForAsync());
        Assert.AreEqual(TimeSpan.FromMilliseconds(400), byDefault.TimeoutDuration);
    }

    [TestMethod]
    public async Task AssertionFailures_NameTheChainTheyRead()
    {
        var page = await ContentAsync(Cells);
        var options = new AssertionOptions { Timeout = 400 };

        var chained = await Assert.ThrowsExceptionAsync<MotusAssertionException>(
            () => Expect.That(page.Locator(".cell").Nth(1).Locator("span")).ToHaveCountAsync(3, options));
        StringAssert.Contains(chained.Message, "Received: 2.");
        StringAssert.Contains(chained.Message, " Locator: Locator(\".cell\").Nth(1).Locator(\"span\").");
        Assert.IsFalse(chained.Message.Contains("Selector:"), chained.Message);
        Assert.AreEqual(".cell", chained.Selector);

        var filtered = await Assert.ThrowsExceptionAsync<MotusAssertionException>(
            () => Expect.That(page.Locator(".cell", new LocatorOptions { HasText = "b0" })).ToHaveTextAsync("nothing", options));
        StringAssert.Contains(filtered.Message, " Locator: Locator(\".cell\").Filter(HasText = \"b0\").");

        // A locator with nothing chained reads as its selector, as it always has.
        var plain = await Assert.ThrowsExceptionAsync<MotusAssertionException>(
            () => Expect.That(page.Locator(".cell")).ToHaveCountAsync(4, options));
        StringAssert.Contains(plain.Message, " Selector: .cell.");
        Assert.IsFalse(plain.Message.Contains("Locator:"), plain.Message);
    }
}
