using System.Runtime.CompilerServices;
using Motus.Abstractions;

namespace Motus;

/// <summary>
/// How many of a test's accessibility violations fail it under the options the audit hook ran with.
/// </summary>
/// <param name="Errors">Error-severity violations that count.</param>
/// <param name="Warnings">Warning-severity violations that count.</param>
internal sealed record AccessibilityEnforcementResult(int Errors, int Warnings)
{
    /// <summary>True when at least one violation counts, so the test fails.</summary>
    public bool Failed => Errors + Warnings > 0;
}

/// <summary>
/// Decides which audit violations fail a test, and keeps the ones that do for each browser context.
/// </summary>
/// <remarks>
/// The decision is made by the audit hook, the one place that holds the options in effect for a
/// context, whether they were set in code, in motus.config.json, in the environment or by
/// <c>motus run --a11y</c>. Both runners then act on that one decision: <c>motus run</c> reads it from
/// <see cref="AccessibilityViolationSink"/>, and the test framework base classes read it here, by the
/// context the test ran in, when the test is cleaned up.
/// </remarks>
internal static class AccessibilityEnforcement
{
    private static readonly ConditionalWeakTable<IBrowserContext, List<AccessibilityViolation>> s_counted = new();

    /// <summary>
    /// True when <paramref name="violation"/> fails the test under <paramref name="options"/>: in
    /// <see cref="AccessibilityMode.Enforce"/>, every error, and every warning when
    /// <see cref="AccessibilityOptions.IncludeWarnings"/> is set. Informational findings never count.
    /// </summary>
    internal static bool Counts(AccessibilityOptions options, AccessibilityViolation violation)
        => options.Mode == AccessibilityMode.Enforce
           && (violation.Severity == AccessibilityViolationSeverity.Error
               || (violation.Severity == AccessibilityViolationSeverity.Warning && options.IncludeWarnings));

    /// <summary>Records a violation that counts against whatever test is using <paramref name="context"/>.</summary>
    internal static void Record(IBrowserContext context, AccessibilityViolation violation)
    {
        var list = s_counted.GetValue(context, _ => []);
        lock (list)
            list.Add(violation);
    }

    /// <summary>
    /// Returns the violations recorded against <paramref name="context"/> and forgets them, so a
    /// context that serves several tests in turn reports each violation once.
    /// </summary>
    internal static IReadOnlyList<AccessibilityViolation> TakeCounted(IBrowserContext context)
    {
        if (!s_counted.TryGetValue(context, out var list))
            return [];

        lock (list)
        {
            var counted = list.ToList();
            list.Clear();
            return counted;
        }
    }

    /// <summary>The message a test fails with when violations count against it.</summary>
    internal static string FailureMessage(int errors, int warnings)
    {
        var counts = (errors, warnings) switch
        {
            ( > 0, > 0) => $"{errors} error-severity and {warnings} warning-severity",
            ( > 0, _) => $"{errors} error-severity",
            _ => $"{warnings} warning-severity",
        };

        return $"Accessibility enforcement failed: {counts} violation(s) detected.";
    }

    /// <summary>
    /// The message a test fails with, followed by one line for each violation, for a run that has
    /// no reporter to list them.
    /// </summary>
    internal static string FailureMessage(IReadOnlyList<AccessibilityViolation> counted)
    {
        var errors = counted.Count(v => v.Severity == AccessibilityViolationSeverity.Error);
        var lines = counted.Select(v =>
            $"  [{v.Severity}] {v.RuleId}: {v.Message}{(v.Selector is not null ? $" ({v.Selector})" : "")}");

        return FailureMessage(errors, counted.Count - errors) + Environment.NewLine
            + string.Join(Environment.NewLine, lines);
    }
}
