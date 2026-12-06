using Motus.Abstractions;
using Motus.Recorder.ActionCapture;
using Motus.Recorder.Records;

namespace Motus.Recorder.Tests.ActionCapture;

/// <summary>
/// Pins that the recorder builds each selector from the element as it was when the user acted on
/// it, not as the page's own handlers left it. Every selector recorded here is replayed on a fresh
/// copy of the page, the page a recorded test starts from, and must find the element it was
/// recorded for there.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class EventTimeSelectorIntegrationTests
{
    private static IBrowser? s_browser;
    private readonly List<IPage> _pages = [];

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
    public void Setup()
    {
        if (s_browser is null)
            Assert.Inconclusive("No browser found; skipping integration tests.");
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        foreach (var page in _pages)
            await page.CloseAsync();
    }

    private async Task<IPage> NewPageAsync(string html)
    {
        var page = await s_browser!.NewPageAsync();
        _pages.Add(page);
        await page.GotoAsync("about:blank");
        await page.SetContentAsync(html);
        return page;
    }

    /// <summary>
    /// Records the given steps on one copy of the page and returns the selector of each action
    /// that needs one, in order.
    /// </summary>
    private async Task<IReadOnlyList<(ActionRecord Action, string? Selector)>> RecordAsync(
        string html, Func<IPage, Task> steps)
    {
        var page = await NewPageAsync(html);
        // A loaded test machine can hold a mouseup back past the default click threshold, which
        // drops the click; these tests are about the selector, not that timing.
        await using var engine = new ActionCaptureEngine(new ActionCaptureOptions { ClickTimeThresholdMs = 5000 });
        await engine.StartAsync(page);
        await steps(page);
        await engine.StopAsync();

        return engine.CapturedActions
            .Where(r => r.Source is ClickAction or FillAction or CheckAction or SelectAction)
            .Select(r => (r.Source, r.Selector))
            .ToList();
    }

    private static async Task ClickAsync(IPage page, string css)
    {
        var box = await page.Locator(css).BoundingBoxAsync();
        Assert.IsNotNull(box, css);
        await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await page.Mouse.DownAsync();
        // Each binding call reaches the recorder on a task of its own, so a mouseup that follows
        // its mousedown at once can be handled first, and the click is then dropped. The pause
        // keeps the two in order; these tests are about the selector, not that delivery.
        await Task.Delay(100);
        await page.Mouse.UpAsync();
        // Gives the inference pump time to resolve the click before the next action runs, so
        // the element it reads has been through its own handler and nothing more.
        await Task.Delay(300);
    }

    private static void AssertSelectors(
        IReadOnlyList<(ActionRecord Action, string? Selector)> recorded, params string[] expected)
        => Assert.AreEqual(
            string.Join(" | ", expected),
            string.Join(" | ", recorded.Select(r => r.Selector ?? "(none)")));

    /// <summary>
    /// Asserts the selector finds exactly one element on a fresh copy of the page, the one whose
    /// attribute, the id unless another is named, has the expected value.
    /// </summary>
    private async Task AssertReplaysAsync(
        string html, string? selector, string expected, string attribute = "id")
    {
        Assert.IsNotNull(selector, $"No selector was recorded for [{attribute}={expected}].");
        var fresh = await NewPageAsync(html);
        var locator = fresh.Locator(selector);
        Assert.AreEqual(1, await locator.CountAsync(), $"{selector} on a fresh page");
        Assert.AreEqual(expected, await locator.GetAttributeAsync(attribute), selector);
    }

    [TestMethod]
    public async Task ControlsThatRelabelThemselves_AreRecordedByTheirTextBeforeTheClick()
    {
        const string html = """
            <span id="toggle" onclick="this.textContent = this.textContent === 'Show more' ? 'Show less' : 'Show more'">Show more</span>
            <div id="like" onclick="this.textContent = 'Liked'">Like</div>
            <button id="copy" onclick="this.textContent = 'Copied!'">Copy</button>
            <span id="plain" onclick="document.title = 'clicked'">Details</span>
            """;

        var recorded = await RecordAsync(html, async page =>
        {
            foreach (var id in new[] { "toggle", "like", "copy", "plain" })
                await ClickAsync(page, "#" + id);
        });

        AssertSelectors(recorded, "text=Show more", "text=Like", "role=button[name=\"Copy\"]", "text=Details");

        await AssertReplaysAsync(html, recorded[0].Selector, "toggle");
        await AssertReplaysAsync(html, recorded[1].Selector, "like");
        await AssertReplaysAsync(html, recorded[2].Selector, "copy");
        await AssertReplaysAsync(html, recorded[3].Selector, "plain");
    }

    [TestMethod]
    public async Task ToggleClickedTwice_RecordsEachClickByTheLabelItHadThen()
    {
        const string html = """
            <span id="toggle" onclick="this.textContent = this.textContent === 'Show more' ? 'Show less' : 'Show more'">Show more</span>
            """;

        var recorded = await RecordAsync(html, async page =>
        {
            await ClickAsync(page, "#toggle");
            await ClickAsync(page, "#toggle");
        });

        AssertSelectors(recorded, "text=Show more", "text=Show less");

        // Replays the two clicks in order, each on the page the one before it left.
        var fresh = await NewPageAsync(html);
        foreach (var (_, selector) in recorded)
        {
            Assert.AreEqual(1, await fresh.Locator(selector!).CountAsync(), selector);
            await fresh.Locator(selector!).ClickAsync();
        }
    }

    [TestMethod]
    public async Task AttributesAndValuesChangedByTheHandler_AreReadAsTheyWereBeforeIt()
    {
        const string html = """
            <button id="mute" aria-label="Mute" onclick="this.setAttribute('aria-label', 'Unmute')">&#128264;</button>
            <input id="follow" type="button" value="Follow" onclick="this.value = 'Following'">
            <input id="other" type="button" value="Share">
            <div class="heart" title="Favorite" onclick="this.classList.add('liked')" style="width:20px;height:20px"></div>
            """;

        var recorded = await RecordAsync(html, async page =>
        {
            await ClickAsync(page, "#mute");
            await ClickAsync(page, "#follow");
            await ClickAsync(page, "div.heart");
        });

        AssertSelectors(recorded, "role=button[name=\"Mute\"]", "text=Follow", "css=div.heart");

        await AssertReplaysAsync(html, recorded[0].Selector, "mute");
        await AssertReplaysAsync(html, recorded[1].Selector, "follow");
        await AssertReplaysAsync(html, recorded[2].Selector, "Favorite", attribute: "title");
    }

    [TestMethod]
    public async Task TextThatOtherControlsHadBeforeTheClick_IsNotUsedToFindTheTarget()
    {
        // Both buttons read "Copy" before the click, so neither the old label (two matches on
        // replay) nor the new one (no match on replay) identifies the button that was clicked.
        const string html = """
            <button id="first" onclick="this.textContent = 'Copied!'">Copy</button>
            <button id="second" onclick="this.textContent = 'Copied!'">Copy</button>
            """;

        var recorded = await RecordAsync(html, page => ClickAsync(page, "#first"));

        Assert.AreEqual(1, recorded.Count);
        Assert.IsFalse(recorded[0].Selector?.Contains("Cop") ?? false, recorded[0].Selector);
        await AssertReplaysAsync(html, recorded[0].Selector, "first");
    }

    [TestMethod]
    public async Task CheckboxRelabeledByItsClickHandler_IsRecordedByItsLabelBeforeTheClick()
    {
        const string html = """
            <input id="sub" type="checkbox" aria-label="Subscribe" onclick="this.setAttribute('aria-label', this.checked ? 'Unsubscribe' : 'Subscribe')">
            <input id="news" type="checkbox" aria-label="Newsletter">
            """;

        var recorded = await RecordAsync(html, page => ClickAsync(page, "#sub"));

        var check = recorded.Single(r => r.Action is CheckAction);
        Assert.AreEqual("role=checkbox[name=\"Subscribe\"]", check.Selector);
        await AssertReplaysAsync(html, check.Selector, "sub");

        var click = recorded.Single(r => r.Action is ClickAction);
        Assert.AreEqual("role=checkbox[name=\"Subscribe\"]", click.Selector);
    }

    [TestMethod]
    public async Task FieldRestyledWhileTyping_IsRecordedByHowItLookedBeforeTheFirstKey()
    {
        const string html = """
            <input class="name" oninput="this.classList.add('dirty')">
            <input class="email">
            """;

        var recorded = await RecordAsync(html, async page =>
        {
            await page.Locator("input.name").FillAsync("Ada");
            await Task.Delay(800);
        });

        var fill = recorded.Single(r => r.Action is FillAction);
        Assert.AreEqual("css=input.name", fill.Selector);

        var fresh = await NewPageAsync(html);
        Assert.AreEqual(1, await fresh.Locator(fill.Selector!).CountAsync(), fill.Selector);
    }

    // The cases below leave the clicked element as it was and change only the page around it. A
    // strategy can then pick another form of the same reading, and the selector it built inside
    // the event can find an element the action added or moved.

    [TestMethod]
    public async Task ClickThatWritesItsLabelIntoAStatusLine_IsRecordedByTheLabel()
    {
        // At the click "Upload" is the only text holding "upload"; after it, "Uploading..." holds
        // it too, so the text strategy quotes the label.
        const string html = """
            <div class="bar"><span class="act" data-name="upload">Upload</span> <span class="act">Delete</span></div>
            <div id="status"></div>
            <script>
              document.querySelector('[data-name=upload]').onclick = () => {
                document.getElementById('status').textContent = 'Uploading...';
              };
            </script>
            """;

        var recorded = await RecordAsync(html, page => ClickAsync(page, "[data-name=upload]"));

        AssertSelectors(recorded, "text=\"Upload\"");
        await AssertReplaysAsync(html, recorded[0].Selector, "upload", attribute: "data-name");
    }

    [TestMethod]
    public async Task ClickThatPrependsAToastHoldingItsLabel_IsRecordedByTheLabel()
    {
        // The toast also moves every element after it, so neither the classes nor the position of
        // the clicked element can stand in for its label.
        const string html = """
            <div class="bar"><div class="act" data-name="upload">Upload</div><div class="act">Delete</div></div>
            <script>
              document.querySelector('[data-name=upload]').onclick = () => {
                const toast = document.createElement('div');
                toast.className = 'toast';
                toast.innerHTML = '<div class="icon">i</div><div class="msg">Uploading...</div>';
                document.body.prepend(toast);
              };
            </script>
            """;

        var recorded = await RecordAsync(html, page => ClickAsync(page, "[data-name=upload]"));

        AssertSelectors(recorded, "text=\"Upload\"");
        await AssertReplaysAsync(html, recorded[0].Selector, "upload", attribute: "data-name");
    }

    [TestMethod]
    public async Task MenuItemThatOpensAConfirmDialog_IsRecordedByItsLabel()
    {
        const string html = """
            <ul class="menu"><li>Edit</li><li data-name="delete">Delete</li></ul>
            <script>
              document.querySelector('[data-name=delete]').onclick = () => {
                const dialog = document.createElement('div');
                dialog.className = 'dialog';
                dialog.innerHTML = '<p>Are you sure you want to delete this item?</p><button>Cancel</button><button>OK</button>';
                document.body.append(dialog);
              };
            </script>
            """;

        var recorded = await RecordAsync(html, page => ClickAsync(page, "[data-name=delete]"));

        AssertSelectors(recorded, "text=\"Delete\"");
        await AssertReplaysAsync(html, recorded[0].Selector, "delete", attribute: "data-name");
    }

    [TestMethod]
    public async Task ElementThatGainsASiblingOfItsTag_IsRecordedAsTheFirstOfItsType()
    {
        // Two elements read "Item", so the text strategy has nothing; the click adds a second div
        // to the clicked one's list, and a toast that moves the list down the body.
        const string html = """
            <div class="list"><div data-name="item">Item</div></div>
            <div class="other"><div>Item</div></div>
            <script>
              document.querySelector('[data-name=item]').onclick = () => {
                const details = document.createElement('div');
                details.textContent = 'Details';
                document.querySelector('.list').append(details);
                const toast = document.createElement('div');
                toast.className = 'toast';
                toast.innerHTML = '<div>Opened</div>';
                document.body.prepend(toast);
              };
            </script>
            """;

        var recorded = await RecordAsync(html, page => ClickAsync(page, "[data-name=item]"));

        AssertSelectors(recorded, "css=div.list > div:nth-of-type(1)");
        await AssertReplaysAsync(html, recorded[0].Selector, "item", attribute: "data-name");
    }

    [TestMethod]
    public async Task ElementMovedByARowInsertedBeforeIt_IsNotRecordedByItsNewPosition()
    {
        // The clicked row moves from second to third. Its position after the click finds nothing
        // on a fresh page, and its position at the click finds another row now, so no position is
        // known to find it alone.
        const string html = """
            <ul class="rows"><li>Row</li><li data-name="second">Row</li></ul>
            <script>
              document.querySelector('[data-name=second]').onclick = () => {
                const row = document.createElement('li');
                row.textContent = 'New';
                document.querySelector('.rows').prepend(row);
              };
            </script>
            """;

        var recorded = await RecordAsync(html, page => ClickAsync(page, "[data-name=second]"));

        Assert.AreEqual(1, recorded.Count);
        if (recorded[0].Selector is not null)
            await AssertReplaysAsync(html, recorded[0].Selector, "second", attribute: "data-name");
    }
}
