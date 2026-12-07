using System.Reflection;
using Motus.Abstractions;
using Motus.Cli.Services;
using Motus.Cli.Services.Reporters;
using Motus.Testing.MSTest;
using AbstractionsTestResult = Motus.Abstractions.TestResult;

namespace Motus.Cli.Tests.Services;

/// <summary>
/// Runs <see cref="MotusTestBase"/> tests through <c>motus run</c> and checks that a reporter a
/// plugin registered on each test's context hears that test start and end, with its outcome.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class PluginReporterRunIntegrationTests
{
    // Not a [TestClass]: run only through TestRunner.
    public class ReportedFixture : MotusTestBase
    {
        protected override LaunchOptions? LaunchOptions => new()
        {
            Plugins = [new ReportingPlugin()],
        };

        public async Task Passes() => await Page.GotoAsync("data:text/html,<p>passes</p>");

        public async Task Fails()
        {
            await Page.GotoAsync("data:text/html,<p>fails</p>");
            throw new InvalidOperationException("intentional failure");
        }
    }

    private static readonly List<string> s_events = [];
    private static bool s_browserAvailable;

    [ClassInitialize]
    public static async Task ClassSetup(TestContext _)
    {
        try
        {
            var probe = await MotusLauncher.LaunchAsync(new LaunchOptions { Headless = true });
            await probe.CloseAsync();
            s_browserAvailable = true;
        }
        catch (FileNotFoundException)
        {
            s_browserAvailable = false;
        }
    }

    [TestInitialize]
    public void Setup()
    {
        if (!s_browserAvailable)
            Assert.Inconclusive("No browser found; skipping integration tests.");
    }

    [TestMethod]
    public async Task PluginReporter_HearsEachTestStartAndEnd_WithItsOutcome()
    {
        var result = await new TestRunner(1).RunAsync(
            [MakeTest(nameof(ReportedFixture.Passes)), MakeTest(nameof(ReportedFixture.Fails))],
            new ConsoleReporter());

        Assert.AreEqual(1, result.Passed);
        Assert.AreEqual(1, result.Failed);

        var prefix = typeof(ReportedFixture).FullName;
        var suite = typeof(ReportedFixture).Assembly.GetName().Name;
        string[] events;
        lock (s_events)
            events = [.. s_events];
        CollectionAssert.AreEqual(
            new[]
            {
                $"TestStart {prefix}.Passes suite={suite}",
                $"TestEnd {prefix}.Passes passed=True",
                $"TestStart {prefix}.Fails suite={suite}",
                $"TestEnd {prefix}.Fails passed=False",
            },
            events);
    }

    private static DiscoveredTest MakeTest(string methodName)
    {
        var type = typeof(ReportedFixture);
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)!;
        return new DiscoveredTest(type, method, $"{type.FullName}.{methodName}", false);
    }

    private sealed class ReportingPlugin : IPlugin
    {
        public string PluginId => "tests.run-reporting";
        public string Name => "Run reporting";
        public string Version => "1.0.0";
        public string? Author => null;
        public string? Description => null;

        public Task OnLoadedAsync(IPluginContext context)
        {
            context.RegisterReporter(new RecordingReporter());
            return Task.CompletedTask;
        }

        public Task OnUnloadedAsync() => Task.CompletedTask;
    }

    private sealed class RecordingReporter : IReporter
    {
        private static Task Record(string e)
        {
            lock (s_events)
                s_events.Add(e);
            return Task.CompletedTask;
        }

        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Record($"RunStart {suite.SuiteName}");
        public Task OnTestStartAsync(TestInfo test) => Record($"TestStart {test.TestName} suite={test.SuiteName}");
        public Task OnTestEndAsync(TestInfo test, AbstractionsTestResult result) => Record($"TestEnd {test.TestName} passed={result.Passed}");
        public Task OnTestRunEndAsync(TestRunSummary summary) => Record("RunEnd");
    }
}
