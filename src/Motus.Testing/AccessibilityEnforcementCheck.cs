using Motus.Abstractions;

namespace Motus.Testing;

/// <summary>
/// Fails a test whose browser context met accessibility violations that count under the audit
/// hook's options, for the test framework base classes to call when a test is cleaned up.
/// </summary>
internal static class AccessibilityEnforcementCheck
{
    /// <summary>
    /// The exception to fail the test with, or null when nothing counts against it.
    /// </summary>
    /// <remarks>
    /// Call it before the context is closed and throw what it returns once the cleanup is done, so
    /// that the context is always given back. Under <c>motus run</c> it returns null: the runner reads
    /// the same decision and fails the test itself, and a cleanup failure there would only be logged.
    /// </remarks>
    internal static Exception? Evaluate(IBrowserContext? context)
    {
        if (context is null || AccessibilityViolationSink.IsCollecting)
            return null;

        var counted = AccessibilityEnforcement.TakeCounted(context);
        if (counted.Count == 0)
            return null;

        return new MotusAssertionException(
            expected: "0 accessibility violations that fail the test",
            actual: $"{counted.Count} violation(s)",
            selector: null,
            pageUrl: null,
            assertionTimeout: TimeSpan.Zero,
            message: AccessibilityEnforcement.FailureMessage(counted));
    }
}
