using System.Text.Json;
using Motus.Abstractions;
using Motus.Tests.Transport;

namespace Motus.Tests.Locator;

[TestClass]
public class LocatorDomScopingTests
{
    private MethodAwareFakeCdpSocket _socket = null!;
    private CdpTransport _transport = null!;
    private CdpSessionRegistry _registry = null!;
    private Motus.Browser _browser = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _socket = new MethodAwareFakeCdpSocket();
        _transport = new CdpTransport(_socket);
        await _transport.ConnectAsync(new Uri("ws://localhost:1234"), CancellationToken.None);
        _registry = new CdpSessionRegistry(_transport);
        _browser = new Motus.Browser(_transport, _registry, process: null, tempUserDataDir: null,
                                     handleSigint: false, handleSigterm: false);
        _socket.Respond("Browser.getVersion", """{"result": {"protocolVersion":"1.3","product":"Chrome/120","revision":"@x","userAgent":"UA","jsVersion":"12"}}""");
        await _browser.InitializeAsync(CancellationToken.None);
    }

    [TestCleanup]
    public async Task Cleanup() => await _transport.DisposeAsync();

    private async Task<IPage> CreatePageAsync()
    {
        _socket.Respond("Target.createBrowserContext", """{"result": {"browserContextId": "ctx-1"}}""");
        _socket.Respond("Target.createTarget", """{"result": {"targetId": "target-1"}}""");
        _socket.Respond("Target.attachToTarget", """{"result": {"sessionId": "session-1"}}""");
        return await _browser.NewPageAsync();
    }

    // Reusable response fragments.
    private static string EvalReturnsArray(int id, string arrObjectId)
        => @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": {""type"": ""object"", ""objectId"": """ + arrObjectId + @"""}}}";

    private static string CallFunctionOnReturnsArray(int id, string arrObjectId)
        => @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": {""type"": ""object"", ""objectId"": """ + arrObjectId + @"""}}}";

    private static string GetPropertiesReturnsElements(int id, params string[] elementObjectIds)
    {
        var items = string.Join(", ", elementObjectIds.Select((oid, i) =>
            @"{""name"": """ + i + @""", ""value"": {""type"": ""object"", ""objectId"": """ + oid + @"""}}"));
        var prefix = elementObjectIds.Length == 0 ? "" : items + ", ";
        return @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": [" + prefix +
               @"{""name"": ""length"", ""value"": {""type"": ""number"", ""value"": " + elementObjectIds.Length + @"}}]}}";
    }

    private static string TextContentResult(int id, string value)
        => @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": {""type"": ""string"", ""value"": """ + value + @"""}}}";

    /// <summary>
    /// Configures the socket to answer a single-parent scoped chain: strategy resolve returns one
    /// parent, the descendant query returns the given child object ids, then a TextContent read
    /// returns <paramref name="textValue"/> against the first child.
    /// </summary>
    private void SetupSingleParentChain(string parentObjectId, string[] childObjectIds, string textValue)
    {
        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-parent"),
                "Runtime.getProperties" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "arr-parent"
                    => GetPropertiesReturnsElements(id, parentObjectId),
                "Runtime.getProperties" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "arr-children"
                    => GetPropertiesReturnsElements(id, childObjectIds),
                "Runtime.callFunctionOn" when envelope.GetProperty("params").GetProperty("objectId").GetString() == parentObjectId
                    => CallFunctionOnReturnsArray(id, "arr-children"),
                "Runtime.callFunctionOn" => TextContentResult(id, textValue),
                _ => throw new InvalidOperationException($"Unexpected CDP method: {method}"),
            };
        });
    }

    // --- Scoped chain under different parent strategies ---

    [TestMethod]
    public async Task ScopedChain_CssParent_QueriesDescendantsUnderParent()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.row").Locator(".cell");
        SetupSingleParentChain("row-1", ["cell-1"], "cell text");

        var text = await locator.TextContentAsync();
        Assert.AreEqual("cell text", text);

        // Verify the descendant query ran against the resolved parent via callFunctionOn, carrying
        // the child selector, not a concatenated CSS string at the document root.
        var sent = _socket.SentMessages.Select(b => System.Text.Encoding.UTF8.GetString(b)).ToList();
        Assert.IsTrue(sent.Any(s => s.Contains("\"method\":\"Runtime.callFunctionOn\"")
                                    && s.Contains("\"objectId\":\"row-1\"")
                                    && s.Contains("querySelectorAll")
                                    && s.Contains(".cell")));
    }

    [TestMethod]
    public async Task ScopedChain_XPathParent_QueriesDescendantsUnderResolvedElement()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("xpath=//section[@id='panel']").Locator(".cell");
        SetupSingleParentChain("panel-1", ["cell-1"], "panel cell");

        var text = await locator.TextContentAsync();
        Assert.AreEqual("panel cell", text);

        var sent = _socket.SentMessages.Select(b => System.Text.Encoding.UTF8.GetString(b)).ToList();
        Assert.IsTrue(sent.Any(s => s.Contains("document.evaluate")), "XPath strategy should be invoked for the parent resolve.");
        Assert.IsTrue(sent.Any(s => s.Contains("\"objectId\":\"panel-1\"") && s.Contains("querySelectorAll")),
            "Descendant query should run under the resolved XPath element.");
    }

    [TestMethod]
    public async Task ScopedChain_TestIdParent_QueriesDescendantsUnderResolvedElement()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("data-testid=grid").Locator(".row");
        SetupSingleParentChain("grid-1", ["row-1"], "row");

        var text = await locator.TextContentAsync();
        Assert.AreEqual("row", text);

        var sent = _socket.SentMessages.Select(b => System.Text.Encoding.UTF8.GetString(b)).ToList();
        Assert.IsTrue(sent.Any(s => s.Contains("data-testid") && s.Contains("grid")),
            "data-testid strategy should be invoked for the parent resolve.");
        Assert.IsTrue(sent.Any(s => s.Contains("\"objectId\":\"grid-1\"") && s.Contains("querySelectorAll")));
    }

    // --- Nth-on-base preserved through scoped chain ---

    [TestMethod]
    public async Task ScopedChain_FirstOnBase_ScopesToFirstParentOnly()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.row").First.Locator(".cell");

        // Base resolves to TWO rows; .First should pick row-A only, so the descendant query runs once.
        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-rows"),
                "Runtime.getProperties" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "arr-rows"
                    => GetPropertiesReturnsElements(id, "row-A", "row-B"),
                "Runtime.getProperties" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "arr-cells-A"
                    => GetPropertiesReturnsElements(id, "cell-A1"),
                "Runtime.callFunctionOn" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "row-A"
                    => CallFunctionOnReturnsArray(id, "arr-cells-A"),
                "Runtime.callFunctionOn" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "cell-A1"
                    => TextContentResult(id, "A1"),
                _ => throw new InvalidOperationException($"Unexpected CDP call: method={method}, params={envelope.GetProperty("params")}"),
            };
        });

        var text = await locator.TextContentAsync();
        Assert.AreEqual("A1", text);

        var sent = _socket.SentMessages.Select(b => System.Text.Encoding.UTF8.GetString(b)).ToList();
        Assert.IsFalse(sent.Any(s => s.Contains("\"objectId\":\"row-B\"")),
            "First() should restrict descendant query to the first base match only.");
    }

    // --- Multi-parent resolution ---

    [TestMethod]
    public async Task ScopedChain_MultipleBaseMatches_QueriesUnderAllParentsInOneCall()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.row").Locator(".cell");

        // Every parent goes to the page in one call, which de-duplicates by node identity there and
        // returns one array. Two parents cost the same two round trips as one.
        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-rows"),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-rows"
                    => GetPropertiesReturnsElements(id, "row-A", "row-B"),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-cells"
                    => GetPropertiesReturnsElements(id, "cell-1", "cell-shared", "cell-2"),
                "Runtime.callFunctionOn" when ObjectIdOf(envelope) == "row-A"
                    => CallFunctionOnReturnsArray(id, "arr-cells"),
                _ => throw new InvalidOperationException($"Unexpected CDP call: method={method}"),
            };
        });

        var handles = await locator.ElementHandlesAsync();

        CollectionAssert.AreEqual(new[] { "cell-1", "cell-shared", "cell-2" },
            handles.Select(h => ((ElementHandle)h).ObjectId).ToArray());

        var calls = Sent("Runtime.callFunctionOn");
        Assert.AreEqual(1, calls.Count, "Each parent was queried in a call of its own.");
        CollectionAssert.AreEqual(new[] { "row-A", "row-B" }, ArgumentObjectIds(calls[0]));
        Assert.AreEqual(4, _socket.SentMessages.Count(m => IsResolutionCall(m)),
            "A chained query should cost the base query's two round trips plus two.");
    }

    // --- Where an index or a filter applies ---

    [TestMethod]
    public async Task IndexAfterChild_IsAppliedToTheDescendantsInThePage()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.row").Locator(".cell").Nth(1);

        SetupChainReturning(["row-A", "row-B"], ["cell-2"], "second cell");

        Assert.AreEqual("second cell", await locator.TextContentAsync());

        var program = FunctionDeclaration(Sent("Runtime.callFunctionOn")[0]);
        StringAssert.Contains(program, "[[\"query\",\".cell\",true],[\"index\",1]]", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task IndexBeforeChild_IsAppliedToTheParentsWithoutAskingThePage()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.row").Nth(1).Locator(".cell");

        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-rows"),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-rows"
                    => GetPropertiesReturnsElements(id, "row-A", "row-B"),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-cells"
                    => GetPropertiesReturnsElements(id, "cell-B1"),
                "Runtime.callFunctionOn" when ObjectIdOf(envelope) == "row-B"
                    => CallFunctionOnReturnsArray(id, "arr-cells"),
                "Runtime.callFunctionOn" when ObjectIdOf(envelope) == "cell-B1"
                    => TextContentResult(id, "B1"),
                _ => throw new InvalidOperationException($"Unexpected CDP call: method={method}, params={envelope.GetProperty("params")}"),
            };
        });

        Assert.AreEqual("B1", await locator.TextContentAsync());

        var stepsCall = Sent("Runtime.callFunctionOn")[0];
        CollectionAssert.AreEqual(new[] { "row-B" }, ArgumentObjectIds(stepsCall));
        StringAssert.Contains(FunctionDeclaration(stepsCall), "[[\"query\",\".cell\",true]]", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task FilterOnTheParent_StaysBeforeTheChildQuery()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.row", new LocatorOptions { HasText = "b0" }).Locator("button")
            .Filter(new LocatorOptions { HasText = "Run" });

        SetupChainReturning(["row-A", "row-B"], ["button-B"], "Run");

        Assert.AreEqual("Run", await locator.TextContentAsync());

        var program = FunctionDeclaration(Sent("Runtime.callFunctionOn")[0]);
        StringAssert.Contains(program,
            "[[\"filter\",\"b0\",null,null],[\"query\",\"button\",true],[\"filter\",\"Run\",null,null]]", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task HasTextOnAPlainLocator_FiltersInOneCall()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("li", new LocatorOptions { HasText = "two" });

        SetupChainReturning(["li-1", "li-2", "li-3"], ["li-2"], "two");

        Assert.AreEqual(1, await locator.CountAsync());
        Assert.AreEqual(1, Sent("Runtime.callFunctionOn").Count,
            "The text of each match was read in a call of its own.");
        StringAssert.Contains(FunctionDeclaration(Sent("Runtime.callFunctionOn")[0]), "[[\"filter\",\"two\",null,null]]", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task IndexOnAPlainLocator_CostsNoExtraCall_AndCountsWhatItPicks()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("li").Nth(1);

        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-li"),
                "Runtime.getProperties" => GetPropertiesReturnsElements(id, "li-1", "li-2", "li-3"),
                _ => throw new InvalidOperationException($"Unexpected CDP call: method={method}"),
            };
        });

        Assert.AreEqual(1, await locator.CountAsync());
        var handles = await locator.ElementHandlesAsync();
        Assert.AreEqual("li-2", ((ElementHandle)handles.Single()).ObjectId);
        Assert.AreEqual(4, _socket.SentMessages.Count(m => IsResolutionCall(m)),
            "Each resolve of an indexed single selector should cost exactly the base query's two round trips.");
        Assert.AreEqual(0, Sent("Runtime.callFunctionOn").Count);

        Assert.AreEqual(0, await page.Locator("li").Nth(3).CountAsync());
    }

    [TestMethod]
    public async Task EmptyStepInThePage_IsReportedWithWhatMatchedBeforeIt()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.row").Locator(".cell").Locator(".x");

        // The page reports the step that left nothing (1, the second step it ran) and how many
        // elements went into it (3), in place of elements.
        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-rows"),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-rows"
                    => GetPropertiesReturnsElements(id, "row-A", "row-B"),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-report"
                    => @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": [" +
                       @"{""name"": ""0"", ""value"": {""type"": ""number"", ""value"": 1}}, " +
                       @"{""name"": ""1"", ""value"": {""type"": ""number"", ""value"": 3}}, " +
                       @"{""name"": ""length"", ""value"": {""type"": ""number"", ""value"": 2}}]}}",
                "Runtime.callFunctionOn" => CallFunctionOnReturnsArray(id, "arr-report"),
                _ => throw new InvalidOperationException($"Unexpected CDP call: method={method}"),
            };
        });

        Assert.AreEqual(0, await locator.CountAsync());
        var ex = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(() => locator.TextContentAsync());
        StringAssert.Contains(ex.Message, "Parent 'Locator(\"div.row\").Locator(\".cell\")' matched 3 element(s)", StringComparison.Ordinal);
        StringAssert.Contains(ex.Message, "descendant selector '.x'", StringComparison.Ordinal);
        Assert.AreEqual("div.row", ex.Selector);
    }

    // Answers a chain whose base matches the given parents and whose steps leave the given
    // elements; a text read on the first remaining element answers textValue.
    private void SetupChainReturning(string[] baseObjectIds, string[] resultObjectIds, string textValue)
    {
        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-base"),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-base"
                    => GetPropertiesReturnsElements(id, baseObjectIds),
                "Runtime.getProperties" when ObjectIdOf(envelope) == "arr-result"
                    => GetPropertiesReturnsElements(id, resultObjectIds),
                "Runtime.callFunctionOn" when ObjectIdOf(envelope) == baseObjectIds[0]
                    => CallFunctionOnReturnsArray(id, "arr-result"),
                "Runtime.callFunctionOn" when ObjectIdOf(envelope) == resultObjectIds[0]
                    => TextContentResult(id, textValue),
                _ => throw new InvalidOperationException($"Unexpected CDP call: method={method}, params={envelope.GetProperty("params")}"),
            };
        });
    }

    private static string? ObjectIdOf(JsonElement envelope) =>
        envelope.GetProperty("params").TryGetProperty("objectId", out var oid) ? oid.GetString() : null;

    private List<JsonElement> Sent(string method) =>
        _socket.SentMessages
            .Select(b => JsonDocument.Parse(b).RootElement.Clone())
            .Where(e => e.GetProperty("method").GetString() == method)
            .ToList();

    private static string[] ArgumentObjectIds(JsonElement call) =>
        call.GetProperty("params").GetProperty("arguments").EnumerateArray()
            .Select(a => a.GetProperty("objectId").GetString()!)
            .ToArray();

    private static string FunctionDeclaration(JsonElement call) =>
        call.GetProperty("params").GetProperty("functionDeclaration").GetString()!;

    // The kinds of call a resolve is made of. The tests that count them read no element before
    // counting, so every such call is part of a resolve.
    private static bool IsResolutionCall(byte[] message)
    {
        var e = JsonDocument.Parse(message).RootElement;
        var method = e.GetProperty("method").GetString();
        return method is "Runtime.evaluate" or "Runtime.getProperties" or "Runtime.callFunctionOn";
    }

    // --- Shadow piercing ---

    [TestMethod]
    public async Task ScopedChain_PierceShadowDefault_UsesQueryShadowInDescendantJs()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.host").Locator(".inner");
        SetupSingleParentChain("host-1", ["inner-1"], "x");

        await locator.TextContentAsync();

        var sent = _socket.SentMessages.Select(b => System.Text.Encoding.UTF8.GetString(b)).ToList();
        Assert.IsTrue(sent.Any(s => s.Contains("queryShadow") && s.Contains("\"objectId\":\"host-1\"") && s.Contains(".inner")));
    }

    [TestMethod]
    public async Task ScopedChain_PierceShadowFalse_UsesPlainQuerySelectorAll()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.host", new LocatorOptions { PierceShadow = false }).Locator(".inner");
        SetupSingleParentChain("host-1", ["inner-1"], "x");

        await locator.TextContentAsync();

        var sent = _socket.SentMessages.Select(b => System.Text.Encoding.UTF8.GetString(b)).ToList();
        var descendantCall = sent.First(s => s.Contains("\"objectId\":\"host-1\"") && s.Contains("Runtime.callFunctionOn"));
        Assert.IsFalse(descendantCall.Contains("queryShadow"),
            "PierceShadow=false should skip the shadow-walking variant of the descendant query.");
        Assert.IsTrue(descendantCall.Contains("querySelectorAll"));
    }

    // --- Zero-parent-match short circuit ---

    [TestMethod]
    public async Task ScopedChain_BaseMatchesZero_ThrowsWithNoDescendantCall()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.missing").Locator(".cell");

        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-empty"),
                "Runtime.getProperties" => GetPropertiesReturnsElements(id),
                _ => throw new InvalidOperationException($"Unexpected CDP call when base matches zero: method={method}"),
            };
        });

        var ex = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(() => locator.TextContentAsync());
        StringAssert.Contains(ex.Message, "No element matches parent selector", StringComparison.Ordinal);
        StringAssert.Contains(ex.Message, "No descendant query was attempted", StringComparison.Ordinal);

        var sent = _socket.SentMessages.Select(b => System.Text.Encoding.UTF8.GetString(b)).ToList();
        Assert.IsFalse(sent.Any(s => s.Contains("Runtime.callFunctionOn")),
            "No descendant query should run when the base match set is empty.");
    }

    // --- Portal-aware diagnostic when parents match but descendants are empty ---

    [TestMethod]
    public async Task ScopedChain_ParentsMatchButDescendantsEmpty_ThrowsWithPortalHint()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator("div.widget").Locator("#portaled");

        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;
            return method switch
            {
                "Runtime.evaluate" => EvalReturnsArray(id, "arr-widgets"),
                "Runtime.getProperties" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "arr-widgets"
                    => GetPropertiesReturnsElements(id, "widget-1"),
                "Runtime.getProperties" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "arr-empty"
                    => GetPropertiesReturnsElements(id),
                "Runtime.callFunctionOn" when envelope.GetProperty("params").GetProperty("objectId").GetString() == "widget-1"
                    => CallFunctionOnReturnsArray(id, "arr-empty"),
                _ => throw new InvalidOperationException($"Unexpected CDP call: method={method}"),
            };
        });

        var ex = await Assert.ThrowsExceptionAsync<ElementNotFoundException>(() => locator.TextContentAsync());
        StringAssert.Contains(ex.Message, "matched 1 element(s)", StringComparison.Ordinal);
        StringAssert.Contains(ex.Message, "portal", StringComparison.Ordinal);
        StringAssert.Contains(ex.Message, "#portaled", StringComparison.Ordinal);
    }
}
