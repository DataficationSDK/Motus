using Motus.Abstractions;
using Motus.Testing;
using Motus.Tests.Plugins;
using Motus.Tests.Transport;

namespace Motus.Tests.Testing;

/// <summary>
/// <see cref="TestReporting"/> tells the reporters registered on a test's context when the test
/// starts and ends, and names the test for whatever else the context reports.
/// </summary>
[TestClass]
public class TestReportingTests
{
    private FakeCdpSocket _socket = null!;
    private CdpTransport _transport = null!;
    private Motus.BrowserContext _context = null!;
    private RecordingReporter _reporter = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _socket = new FakeCdpSocket();
        _transport = new CdpTransport(_socket);
        await _transport.ConnectAsync(new Uri("ws://localhost:1234"), CancellationToken.None);
        var registry = new CdpSessionRegistry(_transport);
        var browser = new Motus.Browser(_transport, registry, process: null, tempUserDataDir: null,
                                        handleSigint: false, handleSigterm: false);
        var initTask = browser.InitializeAsync(CancellationToken.None);
        _socket.Enqueue("""{"id": 1, "result": {"protocolVersion":"1.3","product":"Chrome/120","revision":"@x","userAgent":"UA","jsVersion":"12"}}""");
        await initTask;

        _socket.QueueResponse("""{"id": 2, "result": {"browserContextId": "ctx-1"}}""");
        _context = (Motus.BrowserContext)await browser.NewContextAsync();
        _reporter = new RecordingReporter();
        _context.GetPluginContext().RegisterReporter(_reporter);
    }

    [TestCleanup]
    public async Task Cleanup() => await _transport.DisposeAsync();

    [TestMethod]
    public async Task TestStarted_NamesTheTestByClassAndMethod_AndTheSuiteByAssembly()
    {
        await TestReporting.TestStartedAsync(_context, typeof(TestReportingTests), "SomeTest");

        var expected = new TestInfo($"{typeof(TestReportingTests).FullName}.SomeTest", "Motus.Tests");
        CollectionAssert.AreEqual(new[] { $"TestStart:{expected.TestName}" }, _reporter.Calls);
        Assert.AreEqual(expected, _context.ReporterTestInfo,
            "what the context reports afterwards names the same test");
    }

    [TestMethod]
    public async Task TestEnded_ReportsTheOutcomeOfTheTestThatStarted()
    {
        await TestReporting.TestStartedAsync(_context, typeof(TestReportingTests), "Passing");
        await TestReporting.TestEndedAsync(_context, passed: true);

        await TestReporting.TestStartedAsync(_context, typeof(TestReportingTests), "Failing");
        await TestReporting.TestEndedAsync(_context, passed: false, "expected 1, was 2", "at Failing()");

        var prefix = typeof(TestReportingTests).FullName;
        CollectionAssert.AreEqual(
            new[]
            {
                $"TestStart:{prefix}.Passing", $"TestEnd:{prefix}.Passing:pass",
                $"TestStart:{prefix}.Failing", $"TestEnd:{prefix}.Failing:fail",
            },
            _reporter.Calls);
    }

    [TestMethod]
    public async Task TestEnded_CarriesTheFailureAndADuration()
    {
        var reporter = new ResultCapturingReporter();
        _context.GetPluginContext().RegisterReporter(reporter);

        await TestReporting.TestStartedAsync(_context, typeof(TestReportingTests), "Failing");
        await Task.Delay(20);
        await TestReporting.TestEndedAsync(_context, passed: false, "expected 1, was 2", "at Failing()");

        var result = reporter.Result!;
        Assert.IsFalse(result.Passed);
        Assert.AreEqual("expected 1, was 2", result.ErrorMessage);
        Assert.AreEqual("at Failing()", result.StackTrace);
        Assert.IsTrue(result.DurationMs >= 15, $"duration should cover the test, was {result.DurationMs} ms");
    }

    [TestMethod]
    public async Task TestEnded_ForAPassingTest_DoesNotSayItWasSkipped()
    {
        var reporter = new ResultCapturingReporter();
        _context.GetPluginContext().RegisterReporter(reporter);

        await TestReporting.TestStartedAsync(_context, typeof(TestReportingTests), "Passing");
        await TestReporting.TestEndedAsync(_context, passed: true);

        Assert.IsTrue(reporter.Result!.Passed);
        Assert.IsFalse(reporter.Result.Skipped);
        Assert.IsNull(reporter.Result.SkipReason);
    }

    [TestMethod]
    public async Task TestSkipped_ReportsASkippedResultWithTheReason_AndNoFailure()
    {
        var reporter = new ResultCapturingReporter();
        _context.GetPluginContext().RegisterReporter(reporter);

        await TestReporting.TestStartedAsync(_context, typeof(TestReportingTests), "Skipping");
        await Task.Delay(20);
        await TestReporting.TestSkippedAsync(_context, "not on this platform");

        var result = reporter.Result!;
        Assert.AreEqual($"{typeof(TestReportingTests).FullName}.Skipping", result.TestName);
        Assert.IsTrue(result.Skipped);
        Assert.IsFalse(result.Passed, "a skipped test did not pass");
        Assert.AreEqual("not on this platform", result.SkipReason);
        Assert.IsNull(result.ErrorMessage, "a skipped test did not fail");
        Assert.IsNull(result.StackTrace);
        Assert.IsTrue(result.DurationMs >= 15, $"duration should cover the test, was {result.DurationMs} ms");
        CollectionAssert.AreEqual(
            new[] { $"TestStart:{result.TestName}", $"TestEnd:{result.TestName}:fail" },
            _reporter.Calls,
            "every reporter hears the test end, once");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    public async Task TestSkipped_WithoutAReason_HasANullReason(string? reason)
    {
        var reporter = new ResultCapturingReporter();
        _context.GetPluginContext().RegisterReporter(reporter);

        await TestReporting.TestStartedAsync(_context, typeof(TestReportingTests), "Skipping");
        await TestReporting.TestSkippedAsync(_context, reason);

        Assert.IsTrue(reporter.Result!.Skipped);
        Assert.IsNull(reporter.Result.SkipReason);
    }

    [TestMethod]
    public async Task TestSkipped_WithoutATestStarted_TellsNoOne()
    {
        await TestReporting.TestSkippedAsync(_context, "not on this platform");

        Assert.AreEqual(0, _reporter.Calls.Count);
    }

    [TestMethod]
    public async Task TestEnded_WithoutATestStarted_TellsNoOne()
    {
        await TestReporting.TestEndedAsync(_context, passed: true);

        Assert.AreEqual(0, _reporter.Calls.Count);
    }

    [TestMethod]
    public void ReporterTestInfo_WithNoTestStarted_FallsBackToThePublishedMethodName()
    {
        Assert.AreEqual(new TestInfo(string.Empty, string.Empty), _context.ReporterTestInfo);

        TestMethodNameContext.Set("PublishedByTheRunner");
        try
        {
            Assert.AreEqual(new TestInfo("PublishedByTheRunner", string.Empty), _context.ReporterTestInfo);
        }
        finally
        {
            TestMethodNameContext.Clear();
        }
    }

    private sealed class ResultCapturingReporter : IReporter
    {
        internal Abstractions.TestResult? Result { get; private set; }

        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Task.CompletedTask;
        public Task OnTestStartAsync(TestInfo test) => Task.CompletedTask;
        public Task OnTestEndAsync(TestInfo test, Abstractions.TestResult result) { Result = result; return Task.CompletedTask; }
        public Task OnTestRunEndAsync(TestRunSummary summary) => Task.CompletedTask;
    }
}
