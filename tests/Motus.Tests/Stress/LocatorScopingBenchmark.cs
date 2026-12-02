using System.Diagnostics;
using System.Text.Json;
using Motus.Abstractions;
using Motus.Tests.Transport;

namespace Motus.Tests.Stress;

/// <summary>
/// Wall-clock regression smoke test for the DOM-scoped chained locator path.
/// Resolves a 500-row table's <c>.row .cell</c> chain under a method-aware fake
/// socket so the measurement captures the Motus resolution/allocation overhead
/// rather than real browser round-trips. The absolute budget is generous so the
/// test signals pathological regressions (for example, accidental O(n^2)
/// behavior) rather than ambient CI machine variance.
/// </summary>
[TestClass]
[TestCategory("Stress")]
[TestCategory("Benchmark")]
public class LocatorScopingBenchmark
{
    private const int RowCount = 500;
    private const int BudgetMs = 5_000;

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
        _socket.Respond("Browser.getVersion", @"{""result"": {""protocolVersion"":""1.3"",""product"":""Chrome/120"",""revision"":""@x"",""userAgent"":""UA"",""jsVersion"":""12""}}");
        await _browser.InitializeAsync(CancellationToken.None);
    }

    [TestCleanup]
    public async Task Cleanup() => await _transport.DisposeAsync();

    private async Task<IPage> CreatePageAsync()
    {
        _socket.Respond("Target.createBrowserContext", @"{""result"": {""browserContextId"": ""ctx-1""}}");
        _socket.Respond("Target.createTarget", @"{""result"": {""targetId"": ""target-1""}}");
        _socket.Respond("Target.attachToTarget", @"{""result"": {""sessionId"": ""session-1""}}");
        return await _browser.NewPageAsync();
    }

    [TestMethod]
    public async Task ScopedChain_500Rows_ResolvesWithinBudget()
    {
        var page = await CreatePageAsync();
        var locator = page.Locator(".row").Locator(".cell");

        // Respond to whatever ids the transport assigns, not in FIFO order, so the answer to
        // each call is chosen by what it asked for.
        _socket.SetHandler(envelope =>
        {
            var id = envelope.GetProperty("id").GetInt32();
            var method = envelope.GetProperty("method").GetString()!;

            return method switch
            {
                // Strategy resolve for `.row` returns the 500 row element handles.
                "Runtime.evaluate" => BuildBaseEval(id),
                // The base's Runtime.getProperties (for the row array) returns 500 row elements;
                // the descendant query's Runtime.getProperties returns one cell per row argument
                // the query was handed. The socket disambiguates by inspecting the objectId.
                "Runtime.getProperties" => BuildGetProperties(id, envelope),
                // Descendant query: one Runtime.callFunctionOn over every row, returning an array
                // whose contents depend on the rows it was given.
                "Runtime.callFunctionOn" => BuildCallFunctionOn(id, envelope),
                _ => throw new InvalidOperationException($"Unexpected CDP method in benchmark: {method}"),
            };
        });

        var sw = Stopwatch.StartNew();
        var count = await locator.CountAsync();
        sw.Stop();

        Assert.AreEqual(RowCount, count, "Every row should contribute exactly one distinct cell.");
        Assert.AreEqual(RowCount, _cellsQueried, "The descendant query was not handed every row.");
        Console.WriteLine($"ScopedChain_{RowCount}Rows wall-clock: {sw.ElapsedMilliseconds} ms");
        Assert.IsTrue(sw.ElapsedMilliseconds < BudgetMs,
            $"Scoped chain resolution for {RowCount} rows took {sw.ElapsedMilliseconds} ms, budget {BudgetMs} ms.");
    }

    private static string BuildBaseEval(int id)
        => @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": {""type"": ""object"", ""objectId"": ""arr-rows""}}}";

    private string BuildGetProperties(int id, JsonElement envelope)
    {
        var targetObjectId = envelope.GetProperty("params").GetProperty("objectId").GetString()!;
        if (targetObjectId == "arr-rows")
        {
            var rowItems = string.Join(", ", Enumerable.Range(0, RowCount)
                .Select(i => @"{""name"": """ + i + @""", ""value"": {""type"": ""object"", ""objectId"": ""row-" + i + @"""}}"));
            return @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": [" + rowItems + @", {""name"": ""length"", ""value"": {""type"": ""number"", ""value"": " + RowCount + @"}}]}}";
        }

        // targetObjectId is "arr-cells": one cell per row the query was handed.
        var cellItems = string.Join(", ", Enumerable.Range(0, _cellsQueried)
            .Select(i => @"{""name"": """ + i + @""", ""value"": {""type"": ""object"", ""objectId"": ""cell-" + i + @"""}}"));
        return @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": [" + cellItems + @", {""name"": ""length"", ""value"": {""type"": ""number"", ""value"": " + _cellsQueried + @"}}]}}";
    }

    // The number of distinct rows the descendant query was handed as arguments.
    private int _cellsQueried;

    private string BuildCallFunctionOn(int id, JsonElement envelope)
    {
        _cellsQueried = envelope.GetProperty("params").GetProperty("arguments").EnumerateArray()
            .Select(a => a.GetProperty("objectId").GetString())
            .Where(oid => oid is not null && oid.StartsWith("row-", StringComparison.Ordinal))
            .Distinct()
            .Count();
        return @"{""id"": " + id + @", ""sessionId"": ""session-1"", ""result"": {""result"": {""type"": ""object"", ""objectId"": ""arr-cells""}}}";
    }

}
