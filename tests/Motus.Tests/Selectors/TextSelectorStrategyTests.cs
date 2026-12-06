using System.Text.Json;
using Motus.Abstractions;
using Motus.Tests.Transport;

namespace Motus.Tests.Selectors;

/// <summary>
/// Pins how a <c>text=</c> selector is parsed and the query it sends to the page. What the query
/// matches on a real page is pinned by the integration tests in
/// <c>Motus.Tests.Locator.TextSelectorTests</c>.
/// </summary>
[TestClass]
public class TextSelectorStrategyTests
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

    /// <summary>
    /// Resolves a selector through a strategy against a fake page and returns the expression the
    /// strategy evaluated.
    /// </summary>
    private async Task<string> SentExpressionAsync(ISelectorStrategy strategy, string selector, bool pierceShadow = true)
    {
        _socket.QueueResponse("""{"id": 2, "result": {"browserContextId": "ctx-1"}}""");
        _socket.QueueResponse("""{"id": 3, "result": {"targetId": "target-1"}}""");
        _socket.QueueResponse("""{"id": 4, "result": {"sessionId": "session-1"}}""");
        _socket.QueueResponse("""{"id": 5, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 6, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 7, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 8, "sessionId": "session-1", "result": {}}""");
        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {}}""");
        var page = await _browser.NewPageAsync();

        _socket.QueueResponse("""{"id": 9, "sessionId": "session-1", "result": {"result": {"type": "object", "objectId": "arr-1"}}}""");
        _socket.QueueResponse("""{"id": 10, "sessionId": "session-1", "result": {"result": []}}""");

        var before = _socket.SentMessages.Count;
        var handles = await strategy.ResolveAsync(selector, ((Motus.Page)page).GetFrameForSelectors(), pierceShadow);
        Assert.AreEqual(0, handles.Count);

        for (var i = _socket.SentMessages.Count - 1; i >= before; i--)
        {
            using var doc = JsonDocument.Parse(_socket.GetSentJson(i));
            if (doc.RootElement.GetProperty("method").GetString() == "Runtime.evaluate")
                return doc.RootElement.GetProperty("params").GetProperty("expression").GetString()!;
        }

        Assert.Fail("The strategy sent no Runtime.evaluate.");
        return "";
    }

    // --- Parsing ---

    [TestMethod]
    public void Parse_SplitsTextFromTheQuotedForm()
    {
        Assert.AreEqual(("Save", false), TextSelectorStrategy.Parse("text=Save"));
        Assert.AreEqual(("Save", false), TextSelectorStrategy.Parse("Save"));
        Assert.AreEqual(("Save", true), TextSelectorStrategy.Parse("text=\"Save\""));
        Assert.AreEqual(("Save", true), TextSelectorStrategy.Parse("\"Save\""));
        Assert.AreEqual(("  Save all ", false), TextSelectorStrategy.Parse("text=  Save all "));
        Assert.AreEqual(("", false), TextSelectorStrategy.Parse("text="));
        Assert.AreEqual(("", true), TextSelectorStrategy.Parse("text=\"\""));
    }

    [TestMethod]
    public void Parse_QuotedForm_TakesItsContentLiterally()
    {
        Assert.AreEqual(("\"Hi\"", true), TextSelectorStrategy.Parse("text=\"\"Hi\"\""));
        Assert.AreEqual(("a \\\" b", true), TextSelectorStrategy.Parse("text=\"a \\\" b\""));
    }

    [TestMethod]
    public void Parse_TextWithAQuoteAtOneEndOnly_IsLoose()
    {
        Assert.AreEqual(("\"", false), TextSelectorStrategy.Parse("text=\""));
        Assert.AreEqual(("\"Quoted", false), TextSelectorStrategy.Parse("text=\"Quoted"));
        Assert.AreEqual(("Quoted\"", false), TextSelectorStrategy.Parse("text=Quoted\""));
    }

    [TestMethod]
    public void ReadsAlike_TheLooseAndQuotedFormOfOneText()
    {
        IInPageSelectorGenerator strategy = new TextSelectorStrategy();

        Assert.IsTrue(strategy.ReadsAlike("text=Upload", "text=\"Upload\""));
        Assert.IsTrue(strategy.ReadsAlike("text=\"Upload\"", "text=Upload"));
        Assert.IsFalse(strategy.ReadsAlike("text=Like", "text=Liked"));
        Assert.IsFalse(strategy.ReadsAlike("text=Like", "text=\"Liked\""));
        Assert.IsFalse(strategy.ReadsAlike("text=Save", "text=save"));
    }

    // --- The query sent to the page ---

    [TestMethod]
    public async Task ResolveAsync_Unquoted_SendsALooseMatchOfTheInnermostElement()
    {
        var expression = await SentExpressionAsync(new TextSelectorStrategy(), "Hello");

        StringAssert.Contains(expression, TextMatchScript.Library + "(true)");
        StringAssert.Contains(expression, "var text=\"Hello\";");
        StringAssert.Contains(expression, "t.matcher(text,false)");
        StringAssert.Contains(expression, "t.holdsText(el,matches)");
        Assert.IsFalse(expression.Contains("textContent"), "matching reads text through textOf, not textContent");
    }

    [TestMethod]
    public async Task ResolveAsync_Quoted_SendsAnExactMatch()
    {
        var expression = await SentExpressionAsync(new TextSelectorStrategy(), "\"Exact Text\"");

        StringAssert.Contains(expression, "var text=\"Exact Text\";");
        StringAssert.Contains(expression, "t.matcher(text,true)");
    }

    [TestMethod]
    public async Task ResolveAsync_PierceShadowFalse_TurnsShadowRootsOff()
    {
        var piercing = await SentExpressionAsync(new TextSelectorStrategy(), "Hello");
        var flat = await SentExpressionAsync(new TextSelectorStrategy(), "Hello", pierceShadow: false);

        StringAssert.Contains(piercing, TextMatchScript.Library + "(true)");
        StringAssert.Contains(flat, TextMatchScript.Library + "(false)");
    }

    [TestMethod]
    public async Task ResolveAsync_EncodesTheTextAsAStringLiteral()
    {
        const string Awkward = """Say "hi" [now] \ </script> 'ok'""";

        var expression = await SentExpressionAsync(new TextSelectorStrategy(), "text=" + Awkward);

        StringAssert.Contains(expression, "var text=\"" + JsonEncodedText.Encode(Awkward) + "\";");
    }

    [TestMethod]
    public async Task ResolveAsync_EmptyText_ReturnsBeforeMatching()
    {
        var expression = await SentExpressionAsync(new TextSelectorStrategy(), "text=");

        StringAssert.Contains(expression, "var text=\"\";");
        StringAssert.Contains(expression, "if(!t.norm(text)) return [];");
    }

    /// <summary>
    /// <c>text=</c> and <c>GetByText</c> run the same page-side matcher, so neither can change what
    /// it matches without the other.
    /// </summary>
    [TestMethod]
    public async Task ResolveAsync_SharesItsMatcherWithGetByText()
    {
        var textSelector = await SentExpressionAsync(new TextSelectorStrategy(), "Hello");
        var getByText = await SentExpressionAsync(
            new GetBySelectorStrategy(GetByKind.Text), GetBySelectors.Text("Hello", exact: false));

        StringAssert.Contains(textSelector, TextMatchScript.Library);
        StringAssert.Contains(getByText, TextMatchScript.Library);
        StringAssert.Contains(getByText, "t.holdsText(el,matches)");
    }
}
