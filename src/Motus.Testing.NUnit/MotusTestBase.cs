using System.Collections.Concurrent;
using System.Reflection;
using Motus.Abstractions;
using NUnit.Framework;
using TestStatus = NUnit.Framework.Interfaces.TestStatus;

namespace Motus.Testing.NUnit;

/// <summary>
/// Base class for NUnit browser tests. Launches a browser per fixture
/// and creates an isolated context per test.
/// Compatible with <c>[Parallelizable(ParallelScope.All)]</c>: tests that run at the same time each
/// get their own context and page.
/// </summary>
/// <remarks>
/// NUnit runs all the tests of a fixture on one instance, so fields that a derived class declares
/// are shared by tests that run at the same time. The base class keeps what belongs to each test
/// apart; state of a suite's own belongs in locals, or behind the suite's own locking.
/// </remarks>
public abstract class MotusTestBase
{
    private readonly BrowserFixture _fixture = new();

    // What belongs to each test, under the id NUnit gives the test. Fields would be shared: NUnit runs
    // every test of a fixture on one instance, and under ParallelScope.All runs them at once.
    private readonly ConcurrentDictionary<string, TestState> _tests = new();

    /// <summary>
    /// Override to customize browser launch options.
    /// </summary>
    protected virtual LaunchOptions? LaunchOptions => null;

    /// <summary>
    /// Override to customize per-test context options.
    /// The default viewport is <c>context.viewport</c> from motus.config.json, or 1024x768 when the
    /// file sets none.
    /// </summary>
    protected virtual ContextOptions? ContextOptions => TestBaseDefaults.ContextOptions();

    /// <summary>
    /// The browser instance for this test fixture.
    /// </summary>
    protected IBrowser Browser => _fixture.Browser;

    /// <summary>
    /// The browser context for the current test.
    /// </summary>
    protected IBrowserContext Context => CurrentTest?.Context ?? throw new InvalidOperationException(
        "Context not available. Ensure [SetUp] has run.");

    /// <summary>
    /// The page for the current test.
    /// </summary>
    protected IPage Page => CurrentTest?.Page ?? throw new InvalidOperationException(
        "Page not available. Ensure [SetUp] has run.");

    private TestState? CurrentTest => _tests.TryGetValue(CurrentTestId, out var test) ? test : null;

    /// <summary>
    /// NUnit's id for the running test, which follows the test into its awaits and the tasks it
    /// starts.
    /// </summary>
    /// <remarks>
    /// Outside NUnit's engine, where a host calls the lifecycle methods itself, NUnit stands in a
    /// made-up test whose id can differ between setup, the test and teardown. Every test there
    /// shares one key instead, which holds as long as the host runs one test at a time on an
    /// instance.
    /// </remarks>
    private static string CurrentTestId
        => IsOutsideNUnit ? OutsideNUnitTestId : TestContext.CurrentContext.Test.ID;

    private const string OutsideNUnitTestId = "";

    /// <summary>
    /// How the running test ended, read in teardown.
    /// </summary>
    /// <remarks>
    /// Outside NUnit's engine NUnit's made-up test is always inconclusive, which says nothing about
    /// how the test ended, so it is read as passed there rather than reporting every test as
    /// skipped. A host that knows the outcome, as <c>motus run</c> does, gives the test a context of
    /// its own whose result says it.
    /// </remarks>
    private static TestStatus TestOutcomeStatus
        => IsOutsideNUnit ? TestStatus.Passed : TestContext.CurrentContext.Result.Outcome.Status;

    private static bool IsOutsideNUnit
        => global::NUnit.Framework.Internal.TestExecutionContext.CurrentContext
            is global::NUnit.Framework.Internal.TestExecutionContext.AdhocContext;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        await _fixture.InitializeAsync(LaunchOptions);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await _fixture.DisposeAsync();
    }

    [SetUp]
    public async Task SetUp()
    {
        var testId = CurrentTestId;

        // Left by an earlier test under the same id whose teardown never ran. Its context is closed
        // rather than handed to this test, and rather than holding one of the fixture's slots.
        if (_tests.TryRemove(testId, out var abandoned))
            await CloseContextQuietlyAsync(abandoned.Context);

        var (context, page) = await OpenContextAsync();
        var test = new TestState(context, page);
        _tests[testId] = test;

        try
        {
            var testMethodName = TestMethodNameContext.Current;

            // NUnit's test name carries the arguments of a parameterized case, which keeps the
            // artifacts of one case apart from those of the next.
            var testName = testMethodName ?? TestContext.CurrentContext.Test.Name;
            await TestReporting.TestStartedAsync(context, GetType(), testName);
            test.FailureTracing = new FailureTracing(
                string.IsNullOrEmpty(testName) ? GetType().Name : $"{GetType().Name}.{testName}");
            await test.FailureTracing.StartIfEnabledAsync(context);

            var methodInfo = testMethodName is not null
                ? GetType().GetMethod(testMethodName, BindingFlags.Public | BindingFlags.Instance)
                : TestContext.CurrentContext.Test.Method?.MethodInfo;
            var methodAttr = methodInfo?.GetCustomAttribute<PerformanceBudgetAttribute>();
            var classAttr = GetType().GetCustomAttribute<PerformanceBudgetAttribute>();
            var activeAttr = methodAttr ?? classAttr;
            var budget = activeAttr?.ToBudget();
            PerformanceBudgetContext.Push(budget);
            PerformanceBudgetContext.SetBudget(page, budget);
        }
        catch
        {
            // NUnit does not run the teardown of a setup that threw, so nothing else would close
            // this context, and the next test under the same id must not be given it.
            _tests.TryRemove(new KeyValuePair<string, TestState>(testId, test));
            await CloseContextQuietlyAsync(context);
            throw;
        }
    }

    [TearDown]
    public async Task TearDown()
    {
        var testId = CurrentTestId;
        if (!_tests.TryGetValue(testId, out var test))
        {
            PerformanceBudgetContext.Clear();
            return;
        }

        PerformanceBudgetContext.ClearBudget(test.Page);
        PerformanceBudgetContext.Clear();

        // Read from this test's own context while it is still open, and thrown only once the
        // context has been closed and the test unregistered.
        var accessibilityFailure = AccessibilityEnforcementCheck.Evaluate(test.Context);

        try
        {
            var status = TestOutcomeStatus;
            var testFailed = status == TestStatus.Failed;
            if (test.FailureTracing is not null)
            {
                await test.FailureTracing.StopAsync(test.Context, testFailed);
                ReportFailureArtifacts(test.FailureTracing);
            }

            // A test that failed only on its accessibility audit is reported as failed, for that
            // cause, even one that was skipped: the audit fails the teardown, which fails the test.
            if (testFailed || accessibilityFailure is not null)
            {
                await TestReporting.TestEndedAsync(
                    test.Context,
                    passed: false,
                    testFailed ? TestContext.CurrentContext.Result.Message : accessibilityFailure?.Message,
                    testFailed ? TestContext.CurrentContext.Result.StackTrace : null);
            }
            else if (status is TestStatus.Skipped or TestStatus.Inconclusive)
            {
                // Assert.Ignore ends a test as skipped, and Assert.Inconclusive or an assumption that
                // does not hold as inconclusive. NUnit counts neither as passed or as failed.
                await TestReporting.TestSkippedAsync(test.Context, TestContext.CurrentContext.Result.Message);
            }
            else
            {
                // Passed, which includes Assert.Pass, or Warning: a test that only warned ran to its
                // end without failing.
                await TestReporting.TestEndedAsync(test.Context, passed: true);
            }
        }
        catch (Exception)
        {
            // Browser may have crashed or disconnected; swallow so we don't
            // mask the original test failure with a cleanup exception.
        }
        finally
        {
            // Closed even when tracing failed: this is the only place the context's slot goes back
            // to the fixture. The test stays registered until then, so that Context still answers
            // for it while its teardown runs.
            await CloseContextQuietlyAsync(test.Context);
            _tests.TryRemove(new KeyValuePair<string, TestState>(testId, test));
        }

        if (accessibilityFailure is not null)
            throw accessibilityFailure;
    }

    /// <summary>
    /// Creates the test's context and page, riding through a browser restart.
    /// </summary>
    private async Task<(IBrowserContext Context, IPage Page)> OpenContextAsync()
    {
        // If Chrome crashed during a previous test, the fixture restarts it.
        // Retry context and page creation to ride through the restart window.
        const int maxAttempts = 3;
        for (int attempt = 1; ; attempt++)
        {
            IBrowserContext? context = null;
            try
            {
                context = await _fixture.NewContextAsync(ContextOptions);
                return (context, await context.NewPageAsync());
            }
            catch
            {
                // A context created before the failure holds one of the fixture's slots, and the
                // fixture hands out a fixed few. Dropping it without closing it retires that slot
                // for the rest of the run.
                if (context is not null)
                    await CloseContextQuietlyAsync(context);

                if (attempt >= maxAttempts)
                    throw;

                await Task.Delay(1000 * attempt);
            }
        }
    }

    private async Task CloseContextQuietlyAsync(IBrowserContext context)
    {
        try
        {
            await _fixture.CloseContextAsync(context);
        }
        catch (Exception)
        {
            // The context went with the browser it belonged to.
        }
    }

    private sealed class TestState(IBrowserContext context, IPage page)
    {
        public IBrowserContext Context { get; } = context;

        public IPage Page { get; } = page;

        public FailureTracing? FailureTracing { get; set; }
    }

    /// <summary>
    /// Attaches what was saved for a failed test to its result and says where it went, so the
    /// trace is one click away from the test's entry in the results.
    /// </summary>
    private static void ReportFailureArtifacts(FailureTracing tracing)
    {
        if (tracing.TracePath is not null)
            ReportFailureArtifact(tracing.TracePath, "trace");

        foreach (var path in tracing.ScreenshotPaths)
            ReportFailureArtifact(path, "screenshot");
    }

    private static void ReportFailureArtifact(string path, string kind)
    {
        try
        {
            TestContext.AddTestAttachment(path, $"Motus failure {kind}");
        }
        catch (Exception)
        {
            // The file is still on disk; failing to attach it must not mask the test's own failure.
        }

        try
        {
            TestContext.Out.WriteLine($"Motus: failure {kind} saved to {path}");
        }
        catch (Exception)
        {
            // As above: reporting is a courtesy, never a second failure.
        }
    }
}
