using System.Collections.Concurrent;
using Motus.Abstractions;
using Motus.Testing.MSTest;
using TestResult = Motus.Abstractions.TestResult;

namespace Motus.Testing.MSTest.v4.Tests;

/// <summary>
/// Built against MSTest 4, <see cref="MotusTestBase"/> tells the reporters that plugins registered
/// how each test ended, and why, from the outcome and exception its <c>TestContext</c> gives
/// cleanup. The lifecycle methods are called by hand with a <c>TestContext</c> that holds each
/// outcome in turn.
/// </summary>
[TestClass]
[TestCategory("Integration")]
[DoNotParallelize]
public class ReportedOutcomeTests
{
    [TestMethod]
    public async Task PassedTest_IsReportedAsPassed()
    {
        var result = await RunAsync(UnitTestOutcome.Passed, exception: null);

        Assert.IsTrue(result.Passed);
        Assert.IsFalse(result.Skipped);
        Assert.IsNull(result.ErrorMessage);
    }

    [TestMethod]
    public async Task FailedTest_IsReportedAsFailed_WithItsMessageAndStackTrace()
    {
        var failure = Capture(() => Assert.Fail("intentional failure"));

        var result = await RunAsync(UnitTestOutcome.Failed, failure);

        Assert.IsFalse(result.Passed);
        Assert.IsFalse(result.Skipped);
        Assert.AreEqual(failure.Message, result.ErrorMessage);
        Assert.AreEqual(failure.StackTrace, result.StackTrace);
        StringAssert.Contains(result.ErrorMessage, "intentional failure");
    }

    [TestMethod]
    public async Task InconclusiveTest_IsReportedAsSkipped_WithItsReason()
    {
        var inconclusive = Capture(() => Assert.Inconclusive("could not tell"));

        var result = await RunAsync(UnitTestOutcome.Inconclusive, inconclusive);

        Assert.IsTrue(result.Skipped);
        Assert.IsFalse(result.Passed);
        Assert.AreEqual(inconclusive.Message, result.SkipReason);
        StringAssert.Contains(result.SkipReason, "could not tell");
        Assert.IsNull(result.ErrorMessage, "an inconclusive test did not fail");
        Assert.IsNull(result.StackTrace);
    }

    private static Exception Capture(Action assertion)
    {
        try
        {
            assertion();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("the assertion should have thrown");
    }

    private static async Task<TestResult> RunAsync(UnitTestOutcome outcome, Exception? exception)
    {
        var context = new OutcomeTestContext(nameof(RunAsync));
        var test = new ReportedTests { TestContext = context };
        await test.MotusTestInitialize();
        context.End(outcome, exception);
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

    /// <summary>
    /// A <c>TestContext</c> that, like MSTest's own, holds the test's outcome and the exception
    /// that ended it by the time cleanup runs.
    /// </summary>
    private sealed class OutcomeTestContext(string testName) : TestContext
    {
        private UnitTestOutcome _outcome = UnitTestOutcome.InProgress;

        internal void End(UnitTestOutcome outcome, Exception? exception)
        {
            _outcome = outcome;
            TestException = exception;
        }

        public override UnitTestOutcome CurrentTestOutcome => _outcome;
        public override string TestName => testName;
        public override IDictionary<string, object?> Properties { get; } = new Dictionary<string, object?>();
        public override void AddResultFile(string fileName) { }
        public override void DisplayMessage(MessageLevel messageLevel, string message) { }
        public override void Write(string? message) { }
        public override void Write(string format, params object?[] args) { }
        public override void WriteLine(string? message) { }
        public override void WriteLine(string format, params object?[] args) { }
    }
}
