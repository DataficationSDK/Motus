using Motus.Abstractions;
using Motus.Tests.Transport;

namespace Motus.Tests.Locator;

[TestClass]
public class LocatorParentNavigationTests
{
    private FakeCdpSocket _socket = null!;
    private CdpTransport _transport = null!;
    private CdpSessionRegistry _registry = null!;
    private Motus.Browser _browser = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _socket = new FakeCdpSocket();
        _transport = new CdpTransport(_socket);
        await _transport.ConnectAsync(new Uri("ws://localhost:1234"), CancellationToken.None);
        _registry = new CdpSessionRegistry(_transport);
        _browser = new Motus.Browser(_transport, _registry, process: null, tempUserDataDir: null,
                                     handleSigint: false, handleSigterm: false);
        var initTask = _browser.InitializeAsync(CancellationToken.None);
        _socket.Enqueue("""{"id": 1, "result": {"protocolVersion":"1.3","product":"Chrome/120","revision":"@x","userAgent":"UA","jsVersion":"12"}}""");
        await initTask;
    }

    [TestCleanup]
    public async Task Cleanup() => await _transport.DisposeAsync();

    private async Task<IPage> CreatePageAsync()
    {
        _socket.QueueResponse("""{"id": 2, "result": {"browserContextId": "ctx-1"}}""");
        _socket.QueueResponse("""{"id": 3, "result": {"targetId": "target-1"}}""");
        _socket.QueueResponse("""{"id": 4, "result": {"sessionId": "session-1"}}""");
        _socket.QueueResponse("""{"id": 5, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 6, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 7, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 8, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {}}""");
        return await _browser.NewPageAsync();
    }

    // --- ParseParentPrefix unit tests ---

    [TestMethod]
    public void ParseParentPrefix_SingleDotDot_ReturnsOneStep()
    {
        var (steps, remaining) = Motus.Locator.ParseParentPrefix("..");
        Assert.AreEqual(1, steps);
        Assert.AreEqual(string.Empty, remaining);
    }

    [TestMethod]
    public void ParseParentPrefix_TwoDotDot_ReturnsTwoSteps()
    {
        var (steps, remaining) = Motus.Locator.ParseParentPrefix("../..");
        Assert.AreEqual(2, steps);
        Assert.AreEqual(string.Empty, remaining);
    }

    [TestMethod]
    public void ParseParentPrefix_ThreeLevels_ReturnsThreeSteps()
    {
        var (steps, remaining) = Motus.Locator.ParseParentPrefix("../../..");
        Assert.AreEqual(3, steps);
        Assert.AreEqual(string.Empty, remaining);
    }

    [TestMethod]
    public void ParseParentPrefix_ParentThenChild_ReturnsBoth()
    {
        var (steps, remaining) = Motus.Locator.ParseParentPrefix("../div.x");
        Assert.AreEqual(1, steps);
        Assert.AreEqual("div.x", remaining);
    }

    [TestMethod]
    public void ParseParentPrefix_PlainCss_ReturnsZeroSteps()
    {
        var (steps, remaining) = Motus.Locator.ParseParentPrefix("#id");
        Assert.AreEqual(0, steps);
        Assert.AreEqual("#id", remaining);
    }

    [TestMethod]
    public void ParseParentPrefix_CoincidentalDotsInCss_ReturnsZeroSteps()
    {
        // "..foo" is a CSS class-ish selector, not a parent step.
        var (steps, remaining) = Motus.Locator.ParseParentPrefix("..foo");
        Assert.AreEqual(0, steps);
        Assert.AreEqual("..foo", remaining);
    }

    [TestMethod]
    public void ParseParentPrefix_LeadingWhitespace_IsIgnored()
    {
        var (steps, remaining) = Motus.Locator.ParseParentPrefix("  ..  ");
        Assert.AreEqual(1, steps);
        Assert.AreEqual(string.Empty, remaining);
    }

    // --- Resolution via FakeCdpSocket ---

    // Steps after the base selector run in one Runtime.callFunctionOn, which returns an array of
    // the elements that remain; Runtime.getProperties then reads that array back.
    private void QueueStepsCall(int id, string arrayObjectId) =>
        _socket.QueueResponse(@"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": {""type"": ""object"", ""objectId"": """ + arrayObjectId + @"""}}}");

    private void QueueElements(int id, params string[] objectIds)
    {
        var items = string.Join(", ", objectIds.Select((oid, i) =>
            @"{""name"": """ + i + @""", ""value"": {""type"": ""object"", ""objectId"": """ + oid + @"""}}"));
        var prefix = objectIds.Length == 0 ? "" : items + ", ";
        _socket.QueueResponse(@"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": [" + prefix +
            @"{""name"": ""length"", ""value"": {""type"": ""number"", ""value"": " + objectIds.Length + @"}}]}}");
    }

    // The function the steps call ran, read out of the sent message so the JSON escaping of the
    // message does not get in the way of matching the program inside it.
    private string StepsFunction(int occurrence = 0)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(_socket.GetSentJson("Runtime.callFunctionOn", occurrence));
        return doc.RootElement.GetProperty("params").GetProperty("functionDeclaration").GetString()!;
    }

    [TestMethod]
    public async Task LocatorDotDot_WalksUpOneParent()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("#child").Locator("..");

        // Base resolve: Runtime.evaluate returns an array, getProperties lists one child element.
        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-child"}}}""");
        QueueElements(10, "child-1");

        // The walk runs in the page from child-1 and returns the parent in an array.
        QueueStepsCall(11, "arr-parent");
        QueueElements(12, "parent-1");

        // TextContent on parent-1.
        _socket.QueueResponse("""{"id": 13, "sessionId": "session-1", "result": {"result": {"type": "string", "value": "parent text"}}}""");

        var text = await locator.TextContentAsync();
        Assert.AreEqual("parent text", text);

        var walkCall = _socket.GetSentJson("Runtime.callFunctionOn");
        StringAssert.Contains(walkCall, "\"objectId\":\"child-1\"", StringComparison.Ordinal);
        StringAssert.Contains(StepsFunction(), "parentElement", StringComparison.Ordinal);
        StringAssert.Contains(StepsFunction(), "[[\"parent\",1]]", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task LocatorDotDotDotDot_WalksUpTwoParents()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("#grandchild").Locator("../..");

        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-gc"}}}""");
        QueueElements(10, "gc-1");
        QueueStepsCall(11, "arr-grandparent");
        QueueElements(12, "grandparent-1");
        _socket.QueueResponse("""{"id": 13, "sessionId": "session-1", "result": {"result": {"type": "string", "value": "grandparent"}}}""");

        var text = await locator.TextContentAsync();
        Assert.AreEqual("grandparent", text);

        // One walk of two levels, not two walks.
        StringAssert.Contains(StepsFunction(), "[[\"parent\",2]]", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ConsecutiveDotDotCalls_AreOneWalk()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("#grandchild").Locator("..").Locator("..");

        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-gc"}}}""");
        QueueElements(10, "gc-1");
        QueueStepsCall(11, "arr-grandparent");
        QueueElements(12, "grandparent-1");
        _socket.QueueResponse("""{"id": 13, "sessionId": "session-1", "result": {"result": {"type": "string", "value": "grandparent"}}}""");

        Assert.AreEqual("grandparent", await locator.TextContentAsync());
        StringAssert.Contains(StepsFunction(), "[[\"parent\",2]]", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task FirstThenDotDot_PreservesFirstIndexOnBase()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.cell").First.Locator("..");

        // Base resolve returns TWO cells
        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-cells"}}}""");
        QueueElements(10, "cell-A", "cell-B");

        // The index right after the base is applied without asking the page, so the walk starts
        // from the first cell alone.
        QueueStepsCall(11, "arr-row");
        QueueElements(12, "row-A");
        _socket.QueueResponse("""{"id": 13, "sessionId": "session-1", "result": {"result": {"type": "string", "value": "row A"}}}""");

        var text = await locator.TextContentAsync();
        Assert.AreEqual("row A", text);

        var walkCall = _socket.GetSentJson("Runtime.callFunctionOn");
        StringAssert.Contains(walkCall, "\"objectId\":\"cell-A\"", StringComparison.Ordinal);
        Assert.IsFalse(walkCall.Contains("cell-B", StringComparison.Ordinal),
            "The walk was handed the second cell as well as the first.");
        Assert.IsFalse(StepsFunction().Contains("\"index\"", StringComparison.Ordinal),
            "The leading index was sent to the page instead of applied to the base matches.");
    }

    [TestMethod]
    public async Task DotDotThenDescendant_QueriesUnderParent()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("#child").Locator("..").Locator(".sibling");

        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-child"}}}""");
        QueueElements(10, "child-1");

        // The walk and the query run in the same call, in the order they were written.
        QueueStepsCall(11, "arr-siblings");
        QueueElements(12, "sibling-1");
        _socket.QueueResponse("""{"id": 13, "sessionId": "session-1", "result": {"result": {"type": "string", "value": "sibling"}}}""");

        var text = await locator.TextContentAsync();
        Assert.AreEqual("sibling", text);

        StringAssert.Contains(StepsFunction(), "[[\"parent\",1],[\"query\",\".sibling\",true]]", StringComparison.Ordinal);
        StringAssert.Contains(StepsFunction(), "querySelectorAll", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task DotDotOnDetachedElement_ThrowsElementNotFound()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("html").Locator("..");

        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-html"}}}""");
        QueueElements(10, "html-1");

        // The parentElement of <html> is null, so the walk leaves nothing and the page reports the
        // step that came up empty (0) and how many elements went into it (1).
        QueueStepsCall(11, "arr-none");
        _socket.QueueResponse("""{"id": 12, "sessionId": "session-1", "result": {"result": [{"name": "0", "value": {"type": "number", "value": 0}}, {"name": "1", "value": {"type": "number", "value": 1}}, {"name": "length", "value": {"type": "number", "value": 2}}]}}""");

        var ex = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(() => locator.TextContentAsync());
        StringAssert.Contains(ex.Message, "'html' matched 1 element(s)", StringComparison.Ordinal);
        StringAssert.Contains(ex.Message, ".Locator(\"..\") left none", StringComparison.Ordinal);
        Assert.AreEqual("html", ex.Selector);
    }

    [TestMethod]
    public async Task DotDotAfterChildSelector_WalksUpFromTheChildren()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("#x").Locator("..").Locator(".child").Locator("..");

        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-x"}}}""");
        QueueElements(10, "x-1");
        QueueStepsCall(11, "arr-parents");
        QueueElements(12, "parent-1");
        _socket.QueueResponse("""{"id": 13, "sessionId": "session-1", "result": {"result": {"type": "string", "value": "parent"}}}""");

        Assert.AreEqual("parent", await locator.TextContentAsync());
        StringAssert.Contains(StepsFunction(),
            "[[\"parent\",1],[\"query\",\".child\",true],[\"parent\",1]]", StringComparison.Ordinal);
    }
}
