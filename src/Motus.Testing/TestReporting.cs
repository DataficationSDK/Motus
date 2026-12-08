using Motus.Abstractions;

namespace Motus.Testing;

/// <summary>
/// Tells the reporters that plugins registered on a test's browser context when that test starts
/// and ends. The MSTest and NUnit base classes call it for the context each test gets; a fixture
/// of your own that gives each test its own context can call it the same way.
/// </summary>
/// <remarks>
/// <para>
/// A plugin's reporter is registered on one browser context, so it hears only about the test that
/// runs in that context. Once <see cref="TestStartedAsync"/> has named the test, the accessibility
/// violations and performance metrics reported from the context carry that name as well.
/// </para>
/// <para>
/// Report a test that passed or failed with <see cref="TestEndedAsync"/>, and one that was skipped
/// while it ran, such as by <c>Assert.Ignore</c> or <c>Assert.Inconclusive</c>, with
/// <see cref="TestSkippedAsync"/>.
/// </para>
/// <para>
/// None of the methods throws. A reporter that throws is logged and skipped, and a context that
/// Motus did not create is ignored.
/// </para>
/// </remarks>
public static class TestReporting
{
    /// <summary>
    /// Records that a test is starting in <paramref name="context"/> and calls
    /// <see cref="IReporter.OnTestStartAsync"/> on the reporters registered there.
    /// </summary>
    /// <param name="context">The browser context the test runs in.</param>
    /// <param name="testClass">The class that declares the test. Its assembly names the suite.</param>
    /// <param name="testName">The test's name within its class, or null when it is not known.</param>
    public static async Task TestStartedAsync(IBrowserContext context, Type testClass, string? testName)
    {
        if (context is not BrowserContext concrete)
            return;

        var fullName = string.IsNullOrEmpty(testName) ? testClass.FullName! : $"{testClass.FullName}.{testName}";
        var test = new TestInfo(fullName, testClass.Assembly.GetName().Name ?? string.Empty);
        concrete.BeginTest(test);
        await concrete.Reporters.FireOnTestStartAsync(test).ConfigureAwait(false);
    }

    /// <summary>
    /// Calls <see cref="IReporter.OnTestEndAsync"/> on the reporters registered on
    /// <paramref name="context"/> for the test that <see cref="TestStartedAsync"/> recorded there.
    /// Does nothing when no test was recorded.
    /// </summary>
    /// <remarks>
    /// For a test that was skipped while it ran, call <see cref="TestSkippedAsync"/> instead, so
    /// that the reporters do not count it as passed or as failed.
    /// </remarks>
    /// <param name="context">The browser context the test ran in.</param>
    /// <param name="passed">Whether the test passed.</param>
    /// <param name="errorMessage">The failure message, when the test framework makes it available.</param>
    /// <param name="stackTrace">The failure's stack trace, when the test framework makes it available.</param>
    public static async Task TestEndedAsync(IBrowserContext context, bool passed, string? errorMessage = null, string? stackTrace = null)
    {
        if (context is not BrowserContext { CurrentTest: { } test } concrete)
            return;

        var result = new TestResult(
            test.TestName, passed, concrete.CurrentTestElapsed.TotalMilliseconds,
            passed ? null : errorMessage, passed ? null : stackTrace);
        await concrete.Reporters.FireOnTestEndAsync(test, result).ConfigureAwait(false);
    }

    /// <summary>
    /// Calls <see cref="IReporter.OnTestEndAsync"/> on the reporters registered on
    /// <paramref name="context"/> for the test that <see cref="TestStartedAsync"/> recorded there,
    /// with a result that says the test was skipped while it ran: <see cref="TestResult.Skipped"/>
    /// is true, <see cref="TestResult.Passed"/> is false, and <see cref="TestResult.SkipReason"/>
    /// holds <paramref name="reason"/>. Does nothing when no test was recorded.
    /// </summary>
    /// <param name="context">The browser context the test ran in.</param>
    /// <param name="reason">Why the test was skipped, or null (or empty) when it gave no reason.</param>
    public static async Task TestSkippedAsync(IBrowserContext context, string? reason = null)
    {
        if (context is not BrowserContext { CurrentTest: { } test } concrete)
            return;

        var result = new TestResult(test.TestName, false, concrete.CurrentTestElapsed.TotalMilliseconds)
        {
            Skipped = true,
            SkipReason = string.IsNullOrEmpty(reason) ? null : reason,
        };
        await concrete.Reporters.FireOnTestEndAsync(test, result).ConfigureAwait(false);
    }
}
