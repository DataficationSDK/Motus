using System.Reflection;
using Motus.Abstractions;
using Motus.Cli.Commands;
using Motus.Cli.Services;

namespace Motus.Cli.Tests.Services;

/// <summary>
/// <c>motus run</c> runs xUnit and NUnit suites the way their own frameworks do. Before, it found
/// no test in an xUnit suite and exited 0, and it never ran an NUnit fixture's instance
/// <c>[OneTimeSetUp]</c>, so every test built on <c>MotusTestBase</c> failed without a browser. The
/// suites are in tests/Fixtures; each writes what ran to a log, which these tests read.
/// </summary>
[TestClass]
public class RunnerSuitesTests
{
    private const string LogVariable = "MOTUS_RUNNER_SUITES_LOG";

    private string _logPath = null!;

    [TestInitialize]
    public void CreateLog()
    {
        _logPath = Path.Combine(Path.GetTempPath(), $"motus-runner-suites-{Guid.NewGuid():N}.log");
        Environment.SetEnvironmentVariable(LogVariable, _logPath);
    }

    [TestCleanup]
    public void DeleteLog()
    {
        Environment.SetEnvironmentVariable(LogVariable, null);
        File.Delete(_logPath);
    }

    [TestMethod]
    public async Task XunitClass_RunsEachTestOnANewInstance_WithItsClassFixtureAndLifetime()
    {
        var (tests, result, reporter) = await RunAsync(XunitSuitePath, "RunnerSuites.xUnit.Lifecycle.", workers: 1);

        CollectionAssert.AreEquivalent(
            new[] { "ClassFixtureTests.First", "ClassFixtureTests.Second", "ClassFixtureTests.Skipped", "CollectionTestsA.SeesTheCollectionFixture", "CollectionTestsB.SeesTheCollectionFixture" },
            tests.Select(t => $"{t.ClassName[(t.ClassName.LastIndexOf('.') + 1)..]}.{t.MethodName}").ToArray(),
            "a [Theory] is not run, so a class with nothing else is not a test class");
        Assert.IsTrue(tests.Single(t => t.MethodName == "Skipped").IsIgnored, "[Fact(Skip = ...)] is ignored");
        Assert.AreEqual(4, result.Passed, reporter.Failures);
        Assert.AreEqual(0, result.Failed, reporter.Failures);

        var log = ReadLog();
        Assert.AreEqual(1, log.Count(l => l == "ClassFixtureTests fixture initialized"), "one class fixture for the class");
        foreach (var instance in new[] { "1", "2" })
        {
            CollectionAssert.AreEqual(
                new[]
                {
                    $"ClassFixtureTests constructed {instance}",
                    $"ClassFixtureTests initialized {instance}",
                    $"ClassFixtureTests test on instance {instance}",
                    $"ClassFixtureTests disposed async {instance}",
                    $"ClassFixtureTests disposed {instance}",
                },
                log.Where(l => l.EndsWith(" " + instance, StringComparison.Ordinal)).ToList(),
                "each test gets a new instance, with IAsyncLifetime and then IDisposable");
        }

        CollectionAssert.AreEqual(
            new[] { "ClassFixtureTests fixture disposed async", "ClassFixtureTests fixture disposed" },
            log.Where(l => l.StartsWith("ClassFixtureTests fixture disposed", StringComparison.Ordinal)).ToList());
        Assert.AreEqual(1, log.Count(l => l == "CollectionTests shared resource initialized"), "one collection fixture for the collection");
        Assert.AreEqual(1, log.Count(l => l == "CollectionTests shared resource disposed"));
    }

    /// <summary>
    /// A class's fixtures, and a collection's, are disposed after its last test, not at the end of
    /// the run. A BrowserContextFixture held to the end keeps one of the four context slots, so a
    /// fifth class would wait for one forever.
    /// </summary>
    [TestMethod]
    public async Task XunitFixtures_AreDisposedAfterTheLastTestOfTheirClassAndCollection()
    {
        await RunAsync(XunitSuitePath, "RunnerSuites.xUnit.Lifecycle.", workers: 1);

        var log = ReadLog();
        AssertEachGroupRunsWhole(log, "ClassFixtureTests", "CollectionTests");
        Assert.AreEqual("CollectionTests shared resource disposed", log.Last(l => l.StartsWith("CollectionTests", StringComparison.Ordinal)));
        Assert.AreEqual("ClassFixtureTests fixture disposed", log.Last(l => l.StartsWith("ClassFixtureTests", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A retry of a class's last test builds its fixtures again, and they have to be disposed again
    /// when it finishes. Kept to the end of the run, each would hold one of the four slots, and the
    /// fifth class to be retried would wait for one that never comes back.
    /// </summary>
    [TestMethod]
    public async Task XunitFixturesBuiltForARetry_AreDisposedWhenTheRetryFinishes()
    {
        var reporter = new RecordingReporter();
        await using var discovery = new TestDiscovery();
        var tests = await discovery.DiscoverAsync([XunitSuitePath], "RunnerSuites.xUnit.Retry.");

        var result = await new TestRunner(1).RunAsync(
            tests, reporter, a11yMode: null, enforcePerfBudget: false, coverageReporters: null,
            maxRetries: 1, retryPolicy: RetryPolicy.Flake);

        Assert.AreEqual(6, tests.Count);
        Assert.AreEqual(6, result.Failed);
        foreach (var test in tests)
            StringAssert.Contains(reporter.ErrorOf($"{test.ClassName[(test.ClassName.LastIndexOf('.') + 1)..]}.{test.MethodName}"), "failed on purpose");

        var log = ReadLog();
        Assert.AreEqual(24, log.Count, string.Join(" | ", log));
        for (var i = 0; i < log.Count; i++)
            Assert.AreEqual(i % 2 == 0 ? "Retry slot taken" : "Retry slot returned", log[i], $"line {i}: each attempt returns its slot: {string.Join(" | ", log)}");
    }

    [TestMethod]
    public async Task XunitClassThatCannotBeBuilt_FailsEachTest_SayingWhy()
    {
        var (_, result, reporter) = await RunAsync(XunitSuitePath, "RunnerSuites.xUnit.Failures.", workers: 1);

        Assert.AreEqual(3, result.Failed, reporter.Failures);
        StringAssert.Contains(reporter.ErrorOf("UnresolvedParameterTests.NeverRuns"), "'notAFixture'");
        StringAssert.Contains(reporter.ErrorOf("FailingFixtureTests.First"), "Class fixture ThrowingFixture failed: fixture failed as intended");
        StringAssert.Contains(reporter.ErrorOf("FailingFixtureTests.Second"), "Class fixture ThrowingFixture failed: fixture failed as intended");
    }

    [TestMethod]
    public async Task XunitTestsOfOneClass_NeverOverlap()
    {
        var (_, result, reporter) = await RunAsync(XunitSuitePath, "RunnerSuites.xUnit.Serial.", workers: 8);

        Assert.AreEqual(4, result.Passed, reporter.Failures);
    }

    [TestMethod]
    public async Task NUnitFixture_RunsItsTestsOnOneInstance_BetweenItsOneTimeSetUpAndTearDown()
    {
        var (tests, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.Lifecycle.", workers: 1);

        Assert.AreEqual(5, tests.Count, string.Join(" | ", tests.Select(t => t.FullName)));
        Assert.AreEqual(5, result.Passed, reporter.Failures);

        var log = ReadLog();
        var shared = log.Where(l => l.StartsWith("SharedInstanceFixture ", StringComparison.Ordinal)).ToList();
        Assert.AreEqual("SharedInstanceFixture base one-time setup", shared[0], "base class one-time setup first");
        CollectionAssert.AreEquivalent(
            new[] { "SharedInstanceFixture static one-time setup", "SharedInstanceFixture one-time setup" },
            shared.Skip(1).Take(2).ToList(),
            "static and instance one-time setup both run before the first test");
        Assert.AreEqual(1, shared.Where(l => l.StartsWith("SharedInstanceFixture test on instance", StringComparison.Ordinal)).Distinct().Count(),
            "both tests run on one instance: " + string.Join(" | ", shared));
        CollectionAssert.AreEqual(
            new[] { "SharedInstanceFixture one-time teardown", "SharedInstanceFixture base one-time teardown", "SharedInstanceFixture disposed" },
            shared.TakeLast(3).ToList(),
            "derived class one-time teardown first, then Dispose");

        Assert.IsTrue(log.Contains("NoFixtureAttributeFixture test"), "a fixture without [TestFixture] runs");
        Assert.AreEqual(2, log.Where(l => l.StartsWith("InstancePerTestCaseFixture test on instance", StringComparison.Ordinal)).Distinct().Count(),
            "[FixtureLifeCycle(LifeCycle.InstancePerTestCase)] keeps an instance per test");
        Assert.AreEqual(1, log.Count(l => l == "InstancePerTestCaseFixture static one-time setup"));

        AssertEachGroupRunsWhole(log, "SharedInstanceFixture", "NoFixtureAttributeFixture");
    }

    [TestMethod]
    public async Task NUnitOneTimeSetUpThatThrows_FailsEachTestOfTheFixture_AndStillTearsDown()
    {
        var (_, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.Failures.", workers: 1);

        Assert.AreEqual(2, result.Failed, reporter.Failures);
        StringAssert.Contains(reporter.ErrorOf("FailingOneTimeSetUpFixture.First"), "OneTimeSetUp failed: one-time setup failed as intended");
        StringAssert.Contains(reporter.ErrorOf("FailingOneTimeSetUpFixture.Second"), "OneTimeSetUp failed: one-time setup failed as intended");
        CollectionAssert.AreEqual(new[] { "FailingOneTimeSetUpFixture one-time teardown" }, ReadLog(), "no test runs, and the teardown runs once");
    }

    /// <summary>
    /// A test that skips itself while it runs is skipped, as under NUnit, and Assert.Pass passes. Both
    /// failed before. [TearDown] reads each one's own outcome from NUnit's TestContext.
    /// </summary>
    [TestMethod]
    public async Task NUnitRunTimeSkips_AreSkippedWithTheirReason_AndAssertPassPasses()
    {
        var (tests, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.RunTimeOutcomes.", workers: 1);

        Assert.AreEqual(4, tests.Count);
        Assert.AreEqual(3, result.Skipped, reporter.Failures);
        Assert.AreEqual(1, result.Passed, reporter.Failures);
        Assert.AreEqual(0, result.Failed, reporter.Failures);
        Assert.AreEqual("not on this platform", reporter.SkipReasonOf("RunTimeOutcomesFixture.Ignored"));
        Assert.AreEqual("could not tell", reporter.SkipReasonOf("RunTimeOutcomesFixture.Inconclusive"));
        StringAssert.StartsWith(reporter.SkipReasonOf("RunTimeOutcomesFixture.Assumed"), "precondition not met");
        CollectionAssert.AreEquivalent(
            new[]
            {
                "RunTimeOutcomesFixture Ignored Skipped:Ignored",
                "RunTimeOutcomesFixture Inconclusive Inconclusive",
                "RunTimeOutcomesFixture Assumed Inconclusive",
                "RunTimeOutcomesFixture PassesEarly Passed",
            },
            ReadLog());
    }

    [TestMethod]
    public async Task NUnitRunTimeSkips_DoNotFailTheRun()
    {
        var exitCode = await RunCommand.Build().Parse([NUnitSuitePath, "--filter", "RunnerSuites.NUnit.RunTimeOutcomes.", "--reporter", "console"]).InvokeAsync();

        Assert.AreEqual(0, exitCode);
    }

    /// <summary>
    /// A [TearDown], or a Dispose of an instance per test, that throws fails the test as NUnit does,
    /// keeping the test's own failure or skip reason before it. It used to be logged and the test
    /// passed. The base class's teardown still runs.
    /// </summary>
    [TestMethod]
    public async Task NUnitTearDownThatThrows_FailsTheTest_AndTheBaseTearDownStillRuns()
    {
        var (tests, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.TearDownFailures.", workers: 1);

        Assert.AreEqual(4, tests.Count);
        Assert.AreEqual(4, result.Failed, reporter.Failures);
        const string TearDown = "TearDown : System.InvalidOperationException : teardown failed on purpose";
        Assert.AreEqual(TearDown, reporter.ErrorOf("ThrowingTearDownFixture.Passes"));
        Assert.AreEqual($"body failed on purpose{Environment.NewLine}{TearDown}", reporter.ErrorOf("ThrowingTearDownFixture.Fails"));
        Assert.AreEqual($"not on this platform{Environment.NewLine}{TearDown}", reporter.ErrorOf("ThrowingTearDownFixture.Ignored"));
        Assert.AreEqual("TearDown : System.InvalidOperationException : dispose failed on purpose", reporter.ErrorOf("ThrowingDisposeFixture.Passes"));
        CollectionAssert.AreEquivalent(
            new[] { "ThrowingTearDownFixture Passes released", "ThrowingTearDownFixture Fails released", "ThrowingTearDownFixture Ignored released" },
            ReadLog());
    }

    /// <summary>
    /// A one-time setup that ignores its fixture skips each test, and a static one, of a fixture with
    /// an instance per test, that throws runs once and fails each test without running it. Only the
    /// first test of that fixture used to fail; the rest ran without the setup.
    /// </summary>
    [TestMethod]
    public async Task NUnitOneTimeSetUpOutcome_IsKeptForEachTestOfTheFixture()
    {
        var (tests, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.SetupOutcomes.", workers: 4);

        Assert.AreEqual(4, tests.Count);
        Assert.AreEqual(2, result.Skipped, reporter.Failures);
        Assert.AreEqual(2, result.Failed, reporter.Failures);
        Assert.AreEqual("OneTimeSetUp: fixture does not apply", reporter.SkipReasonOf("IgnoringOneTimeSetUpFixture.First"));
        Assert.AreEqual("OneTimeSetUp: fixture does not apply", reporter.SkipReasonOf("IgnoringOneTimeSetUpFixture.Second"));
        Assert.AreEqual("OneTimeSetUp failed: one-time setup failed as intended", reporter.ErrorOf("FailingStaticOneTimeSetUpFixture.First"));
        Assert.AreEqual("OneTimeSetUp failed: one-time setup failed as intended", reporter.ErrorOf("FailingStaticOneTimeSetUpFixture.Second"));
        CollectionAssert.AreEqual(new[] { "FailingStaticOneTimeSetUpFixture one-time setup" }, ReadLog(), "the setup runs once and no test runs");
    }

    /// <summary>The tests of a fixture share its instance, so they never run at once, whatever [Parallelizable] says.</summary>
    [TestMethod]
    public async Task NUnitTestsOfOneFixture_NeverOverlap()
    {
        var (_, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.Serial.", workers: 8);

        Assert.AreEqual(4, result.Passed, reporter.Failures);
    }

    /// <summary>
    /// [TearDown] reads each test's own name and outcome from NUnit's TestContext. Outside NUnit's
    /// engine NUnit reported every test as inconclusive, so MotusTestBase took a failed test for one
    /// that had not failed and kept no failure trace for it. [SetUp] and [TearDown] see one test id,
    /// of the test's own.
    /// </summary>
    [TestMethod]
    public async Task NUnitTearDown_ReadsTheOutcomeOfItsOwnTest()
    {
        var (tests, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.Outcome.", workers: 8);

        Assert.AreEqual(8, tests.Count);
        Assert.AreEqual(4, result.Passed, reporter.Failures);
        Assert.AreEqual(4, result.Failed, reporter.Failures);
        CollectionAssert.AreEquivalent(
            new[]
            {
                "OutcomeFixtureA FailsAnAssertion Failed", "OutcomeFixtureA Passes Passed", "OutcomeFixtureA Throws Failed", "OutcomeFixtureA PassesAfterAFailure Passed",
                "OutcomeFixtureB FailsAnAssertion Failed", "OutcomeFixtureB Passes Passed", "OutcomeFixtureB Throws Failed", "OutcomeFixtureB PassesAfterAFailure Passed",
            },
            ReadLog().Where(l => !l.Contains(" id ", StringComparison.Ordinal)).ToList());

        var ids = ReadLog().Where(l => l.Contains(" id ", StringComparison.Ordinal)).GroupBy(l => l[..l.IndexOf(" id ", StringComparison.Ordinal)]).ToList();
        Assert.AreEqual(8, ids.Count);
        foreach (var test in ids)
        {
            var seen = test.Select(l => l[(l.IndexOf(" id ", StringComparison.Ordinal) + 4)..]).ToList();
            Assert.AreEqual(2, seen.Count, test.Key);
            Assert.AreEqual(1, seen.Distinct().Count(), $"{test.Key}: setup and teardown saw different test ids: {string.Join(", ", seen)}");
            Assert.IsFalse(string.IsNullOrEmpty(seen[0]), test.Key);
        }

        Assert.AreEqual(8, ids.Select(g => g.First()[(g.First().IndexOf(" id ", StringComparison.Ordinal) + 4)..]).Distinct().Count(), "each test has an id of its own");
    }

    [TestMethod]
    [TestCategory("Integration")]
    public async Task NUnitFixturesOnMotusTestBase_GetTheirBrowser()
    {
        var (tests, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.Browser.", workers: 4);

        Assert.AreEqual(4, tests.Count);
        Assert.AreEqual(4, result.Passed, reporter.Failures);
    }

    /// <summary>
    /// The NUnit base class keeps each test's context and page under NUnit's id for the test. Under
    /// motus run every test has an id of its own from setup to teardown, so no two tests of a
    /// fixture share a page, a failed test reads as failed in teardown, and each context is closed:
    /// twelve tests on four context slots would otherwise stop short.
    /// </summary>
    [TestMethod]
    [TestCategory("Integration")]
    [Timeout(180_000)]
    public async Task NUnitMotusTestBase_GivesEachTestItsOwnPage_AndSeesItsOutcome()
    {
        var (tests, result, reporter) = await RunAsync(NUnitSuitePath, "RunnerSuites.NUnit.PerTestPage.", workers: 4);

        Assert.AreEqual(12, tests.Count);
        Assert.AreEqual(10, result.Passed, reporter.Failures);
        Assert.AreEqual(2, result.Failed, reporter.Failures);
        StringAssert.Contains(reporter.ErrorOf("PerTestPageFixtureA.FailsOnPurpose"), "failed on purpose");
        StringAssert.Contains(reporter.ErrorOf("PerTestPageFixtureB.FailsOnPurpose"), "failed on purpose");

        var log = ReadLog();
        foreach (var fixture in new[] { "PerTestPageFixtureA", "PerTestPageFixtureB" })
        {
            foreach (var method in new[] { "First", "Second", "FailsOnPurpose", "Fourth", "Fifth", "Sixth" })
            {
                var prefix = $"{fixture} {method} ";
                var lines = log.Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).Select(l => l[prefix.Length..]).ToList();
                var ids = lines.Where(l => l.StartsWith("id ", StringComparison.Ordinal)).Distinct().ToList();
                Assert.AreEqual(1, ids.Count, $"{prefix}saw more than one test id: {string.Join(", ", lines)}");
                Assert.IsTrue(ids[0].Length > "id ".Length, $"{prefix}has no test id");
                CollectionAssert.Contains(lines, method == "FailsOnPurpose" ? "Failed" : "Passed", prefix + string.Join(", ", lines));
            }
        }

        var allIds = log.Where(l => l.Contains(" id ", StringComparison.Ordinal)).Select(l => l[(l.IndexOf(" id ", StringComparison.Ordinal) + 4)..]).Distinct().Count();
        Assert.AreEqual(12, allIds, "each test has an id of its own");
    }

    /// <summary>
    /// The xUnit adapter's own suite: classes that share the process's browser through
    /// BrowserContextFixture, six more than the four contexts allowed open at once, classes in a
    /// collection named after MotusCollection, and collections with a browser of their own.
    /// </summary>
    [TestMethod]
    [TestCategory("Integration")]
    public async Task XunitAdapterSuite_PassesUnderMotusRun()
    {
        var path = FixturePath("XunitAdapterTestsOutput", "Motus.Testing.xUnit.Tests.dll");
        var (tests, result, reporter) = await RunAsync(path, filter: null, workers: 4);

        var runnable = tests.Count(t => !t.IsIgnored);
        Assert.IsTrue(runnable >= 20, $"found {runnable}: {string.Join(" | ", tests.Select(t => t.FullName))}");
        Assert.AreEqual(runnable, result.Passed, reporter.Failures);
    }

    /// <summary>
    /// Under motus run an xUnit test on BrowserContextFixture is judged by the runner, from the mode
    /// its browser was launched with: enforce fails it, and warn passes it with the violation reported.
    /// </summary>
    [TestMethod]
    [TestCategory("Integration")]
    public async Task XunitBrowserContextFixture_ViolationsAreJudgedByTheRunner()
    {
        var (tests, result, reporter) = await RunAsync(XunitSuitePath, "RunnerSuites.xUnit.Accessibility.", workers: 1);

        Assert.AreEqual(2, tests.Count, string.Join(" | ", tests.Select(t => t.FullName)));
        Assert.AreEqual(1, result.Failed, reporter.Failures);
        Assert.AreEqual(1, result.Passed, reporter.Failures);
        Assert.AreEqual(
            "Accessibility enforcement failed: 1 error-severity violation(s) detected.",
            reporter.ErrorOf("EnforceTests.ImageWithoutAlt"));
        CollectionAssert.Contains(reporter.ViolationsOf("WarnTests.ImageWithoutAlt"), "a11y-alt-text");
    }

    [TestMethod]
    public async Task AssemblyWithNoTests_FailsTheRun()
    {
        var path = typeof(IReporter).Assembly.Location;

        await using (var discovery = new TestDiscovery())
        {
            var tests = await discovery.DiscoverAsync([path], null);

            Assert.AreEqual(0, tests.Count);
            CollectionAssert.AreEqual(new[] { path }, discovery.EmptyAssemblies.ToArray());
        }

        Assert.AreEqual(1, await RunCommand.Build().Parse([path, "--reporter", "console"]).InvokeAsync());
    }

    [TestMethod]
    public async Task FilterThatMatchesNoTest_FailsTheRun()
    {
        var path = typeof(RunnerSuitesTests).Assembly.Location;

        var exitCode = await RunCommand.Build().Parse([path, "--filter", "NoTestHasThisName_5c1e", "--reporter", "console"]).InvokeAsync();

        Assert.AreEqual(1, exitCode);
    }

    private static string XunitSuitePath => FixturePath("RunnerSuitesXunitOutput", "Motus.Fixtures.RunnerSuites.xUnit.dll");

    private static string NUnitSuitePath => FixturePath("RunnerSuitesNUnitOutput", "Motus.Fixtures.RunnerSuites.NUnit.dll");

    private static async Task<(List<DiscoveredTest> Tests, TestRunResult Result, RecordingReporter Reporter)> RunAsync(string path, string? filter, int workers)
    {
        var reporter = new RecordingReporter();
        await using var discovery = new TestDiscovery();
        var tests = await discovery.DiscoverAsync([path], filter);
        var result = await new TestRunner(workers).RunAsync(tests, reporter);
        return (tests, result, reporter);
    }

    private List<string> ReadLog() => File.Exists(_logPath) ? [.. File.ReadAllLines(_logPath)] : [];

    /// <summary>
    /// With one worker, each group of lines, from its setup to its teardown, comes as one block. Had
    /// a teardown waited for the end of the run, it would come after another group's lines.
    /// </summary>
    private static void AssertEachGroupRunsWhole(List<string> log, params string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            var indexes = log.Select((line, index) => (line, index))
                .Where(e => e.line.StartsWith(prefix + " ", StringComparison.Ordinal))
                .Select(e => e.index)
                .ToList();
            Assert.IsTrue(indexes.Count > 0, $"nothing from {prefix} in: {string.Join(" | ", log)}");
            Assert.AreEqual(indexes.Count, indexes[^1] - indexes[0] + 1, $"{prefix} is interrupted by another class: {string.Join(" | ", log)}");
        }
    }

    private static string FixturePath(string key, string fileName)
    {
        var output = typeof(RunnerSuitesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == key).Value!;
        return Path.GetFullPath(Path.Combine(output, $"net{Environment.Version.Major}.0", fileName));
    }

    private sealed class RecordingReporter : IReporter, IAccessibilityReporter
    {
        private readonly Dictionary<string, string?> _errors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string?> _skipReasons = new(StringComparer.Ordinal);
        private readonly List<(string Test, string RuleId)> _violations = [];

        public string SkipReasonOf(string classAndMethod)
        {
            lock (_errors)
                return _skipReasons.Single(e => e.Key.EndsWith("." + classAndMethod, StringComparison.Ordinal)).Value ?? "";
        }

        public List<string> ViolationsOf(string classAndMethod)
        {
            lock (_violations)
                return _violations.Where(v => v.Test.EndsWith("." + classAndMethod, StringComparison.Ordinal)).Select(v => v.RuleId).ToList();
        }

        public Task OnAccessibilityViolationAsync(AccessibilityViolation violation, TestInfo test)
        {
            lock (_violations)
                _violations.Add((test.TestName, violation.RuleId));
            return Task.CompletedTask;
        }

        public string Failures
        {
            get
            {
                lock (_errors)
                    return string.Join(" | ", _errors.Where(e => e.Value is not null).Select(e => $"{e.Key}: {e.Value}"));
            }
        }

        public string ErrorOf(string classAndMethod)
        {
            lock (_errors)
                return _errors.Single(e => e.Key.EndsWith("." + classAndMethod, StringComparison.Ordinal)).Value ?? "";
        }

        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Task.CompletedTask;

        public Task OnTestStartAsync(TestInfo test) => Task.CompletedTask;

        public Task OnTestEndAsync(TestInfo test, Motus.Abstractions.TestResult result)
        {
            lock (_errors)
            {
                _errors[test.TestName] = result.Passed ? null : result.ErrorMessage;
                if (result.Skipped)
                    _skipReasons[test.TestName] = result.SkipReason;
            }

            return Task.CompletedTask;
        }

        public Task OnTestRunEndAsync(TestRunSummary summary) => Task.CompletedTask;
    }
}
