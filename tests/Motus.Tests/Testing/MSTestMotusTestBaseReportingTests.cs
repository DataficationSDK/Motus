using System.Collections;
using System.Collections.Concurrent;
using Motus.Abstractions;
using Motus.Testing.MSTest;
using TestResult = Motus.Abstractions.TestResult;

namespace Motus.Tests.Testing;

/// <summary>
/// The MSTest <see cref="MotusTestBase"/> tells the reporters that plugins registered how each test
/// ended, from the outcome its <c>TestContext</c> gives cleanup. The lifecycle methods are called by
/// hand with a <c>TestContext</c> that holds each outcome in turn.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class MSTestMotusTestBaseReportingTests
{
    [TestMethod]
    public async Task PassedTest_IsReportedAsPassed()
    {
        var result = await RunAsync(UnitTestOutcome.Passed);

        Assert.IsTrue(result.Passed);
        Assert.IsFalse(result.Skipped);
        Assert.IsNull(result.ErrorMessage);
    }

    [TestMethod]
    [DataRow(UnitTestOutcome.Failed)]
    [DataRow(UnitTestOutcome.Error)]
    [DataRow(UnitTestOutcome.Timeout)]
    public async Task FailedTest_IsReportedAsFailed(UnitTestOutcome outcome)
    {
        var result = await RunAsync(outcome);

        Assert.IsFalse(result.Passed);
        Assert.IsFalse(result.Skipped);
        Assert.IsNull(result.SkipReason);
    }

    [TestMethod]
    public async Task InconclusiveTest_IsReportedAsSkipped_NotAsFailed()
    {
        var result = await RunAsync(UnitTestOutcome.Inconclusive);

        Assert.IsTrue(result.Skipped);
        Assert.IsFalse(result.Passed);
        Assert.IsNull(result.ErrorMessage, "an inconclusive test did not fail");
        Assert.IsNull(result.StackTrace);
    }

    private static async Task<TestResult> RunAsync(UnitTestOutcome outcome)
    {
        var test = new ReportedTests { TestContext = new OutcomeTestContext(nameof(RunAsync)) };
        await test.MotusTestInitialize();
        ((OutcomeTestContext)test.TestContext).Outcome = outcome;
        await test.MotusTestCleanup();

        Assert.IsTrue(ReportedTests.Results.TryDequeue(out var result), "the reporter should hear the test end");
        Assert.AreEqual($"{typeof(ReportedTests).FullName}.{nameof(RunAsync)}", result.TestName);
        Assert.IsTrue(ReportedTests.Results.IsEmpty, "the reporter should hear the test end once");
        return result;
    }

    /// <summary>Not a test class of its own: its lifecycle is driven by the tests above.</summary>
    private sealed class ReportedTests : MotusTestBase
    {
        internal static ConcurrentQueue<TestResult> Results { get; } = new();

        protected override LaunchOptions? LaunchOptions => new() { Plugins = [new ReportingPlugin()] };

        private sealed class ReportingPlugin : IPlugin, IReporter
        {
            public string PluginId => "tests.mstest-outcomes";
            public string Name => "MSTest outcomes";
            public string Version => "1.0.0";
            public string? Author => null;
            public string? Description => null;
            public Task OnLoadedAsync(IPluginContext context) { context.RegisterReporter(this); return Task.CompletedTask; }
            public Task OnUnloadedAsync() => Task.CompletedTask;
            public Task OnTestRunStartAsync(TestSuiteInfo suite) => Task.CompletedTask;
            public Task OnTestStartAsync(TestInfo test) => Task.CompletedTask;
            public Task OnTestEndAsync(TestInfo test, TestResult result) { Results.Enqueue(result); return Task.CompletedTask; }
            public Task OnTestRunEndAsync(TestRunSummary summary) => Task.CompletedTask;
        }
    }

    /// <summary>A <c>TestContext</c> whose outcome the test sets, as MSTest does before cleanup.</summary>
    private sealed class OutcomeTestContext(string testName) : TestContext
    {
        internal UnitTestOutcome Outcome { get; set; } = UnitTestOutcome.InProgress;

        public override UnitTestOutcome CurrentTestOutcome => Outcome;
        public override string TestName => testName;
        public override IDictionary Properties { get; } = new Hashtable();
        public override void AddResultFile(string fileName) { }
        public override void Write(string? message) { }
        public override void Write(string format, params object?[] args) { }
        public override void WriteLine(string? message) { }
        public override void WriteLine(string format, params object?[] args) { }
    }
}
