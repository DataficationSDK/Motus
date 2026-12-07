using Motus.Abstractions;
using Motus.Testing.MSTest;
using TestResult = Motus.Abstractions.TestResult;

namespace Motus.Tests.Testing;

/// <summary>
/// A reporter a plugin registers hears, through <see cref="MotusTestBase"/>, that the test in its
/// context has started, and receives that test's performance metrics and accessibility
/// violations under the test's own name.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class PluginReporterIntegrationTests : MotusTestBase
{
    protected override LaunchOptions? LaunchOptions => new()
    {
        Plugins = [new ReportingPlugin()],
        Accessibility = new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Warn },
        Performance = new PerformanceOptions { Enable = true },
    };

    [TestMethod]
    public async Task Reporter_HearsTheTestStart_AndItsMetricsAndViolations_UnderTheTestsName()
    {
        // Plugins load into each context as it is created, so the reporter built last is the one
        // registered on this test's context.
        var reporter = ReportingPlugin.Latest!;
        var expected = $"{typeof(PluginReporterIntegrationTests).FullName}.{nameof(Reporter_HearsTheTestStart_AndItsMetricsAndViolations_UnderTheTestsName)}";

        await Page.GotoAsync("data:text/html,<title>t</title><img src=x>");

        var events = reporter.Snapshot();
        CollectionAssert.Contains(events, $"TestStart {expected} suite=Motus.Tests");
        CollectionAssert.Contains(events, $"Performance {expected} suite=Motus.Tests");
        CollectionAssert.Contains(events, $"Accessibility a11y-alt-text {expected} suite=Motus.Tests");
        Assert.IsFalse(events.Any(e => e.StartsWith("Run", StringComparison.Ordinal)),
            "a reporter on a context is never told about the run as a whole");
    }

    private sealed class ReportingPlugin : IPlugin
    {
        internal static RecordingReporter? Latest;

        public string PluginId => "tests.reporting";
        public string Name => "Reporting";
        public string Version => "1.0.0";
        public string? Author => null;
        public string? Description => null;

        public Task OnLoadedAsync(IPluginContext context)
        {
            var reporter = new RecordingReporter();
            Latest = reporter;
            context.RegisterReporter(reporter);
            return Task.CompletedTask;
        }

        public Task OnUnloadedAsync() => Task.CompletedTask;
    }

    internal sealed class RecordingReporter : IReporter, IAccessibilityReporter, IPerformanceReporter
    {
        private readonly List<string> _events = [];

        internal string[] Snapshot()
        {
            lock (_events)
                return [.. _events];
        }

        private Task Record(string e)
        {
            lock (_events)
                _events.Add(e);
            return Task.CompletedTask;
        }

        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Record($"RunStart {suite.SuiteName}");
        public Task OnTestStartAsync(TestInfo test) => Record($"TestStart {test.TestName} suite={test.SuiteName}");
        public Task OnTestEndAsync(TestInfo test, TestResult result) => Record($"TestEnd {test.TestName} passed={result.Passed}");
        public Task OnTestRunEndAsync(TestRunSummary summary) => Record("RunEnd");
        public Task OnAccessibilityViolationAsync(AccessibilityViolation violation, TestInfo test) =>
            Record($"Accessibility {violation.RuleId} {test.TestName} suite={test.SuiteName}");
        public Task OnPerformanceMetricsCollectedAsync(PerformanceMetrics metrics, PerformanceBudgetResult? budgetResult, TestInfo test) =>
            Record($"Performance {test.TestName} suite={test.SuiteName}");
    }
}
