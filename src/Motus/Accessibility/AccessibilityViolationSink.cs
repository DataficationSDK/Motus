using Motus.Abstractions;

namespace Motus;

/// <summary>
/// Ambient violation collector that bridges the accessibility audit hook (Motus core)
/// with the test runner (CLI). Uses <see cref="AsyncLocal{T}"/> so each async test
/// flow gets its own isolated violation list, supporting parallel test execution.
/// </summary>
internal static class AccessibilityViolationSink
{
    private static readonly AsyncLocal<Collection?> _current = new();

    /// <summary>
    /// Starts collecting violations for the current async flow.
    /// Call before each test begins.
    /// </summary>
    internal static void Begin() => _current.Value = new Collection();

    /// <summary>
    /// True while a runner is collecting for the current async flow. The test framework base
    /// classes read it to leave the test's outcome to <c>motus run</c>, so a failure is reported once.
    /// </summary>
    internal static bool IsCollecting => _current.Value is not null;

    /// <summary>
    /// Adds a violation to the current async flow's collection, with whether it fails the test
    /// under the options the audit hook ran with. No-op if <see cref="Begin"/> was not called.
    /// </summary>
    internal static void Add(AccessibilityViolation violation, bool counts = false)
    {
        var collection = _current.Value;
        if (collection is null)
            return;

        lock (collection)
        {
            collection.Violations.Add(violation);
            if (counts && violation.Severity == AccessibilityViolationSeverity.Error)
                collection.Errors++;
            else if (counts)
                collection.Warnings++;
        }
    }

    /// <summary>
    /// How many of the violations collected so far fail the test, or null when <see cref="Begin"/>
    /// was not called. Read it before <see cref="End"/>, which clears the collection.
    /// </summary>
    internal static AccessibilityEnforcementResult? Enforcement()
    {
        var collection = _current.Value;
        if (collection is null)
            return null;

        lock (collection)
            return new AccessibilityEnforcementResult(collection.Errors, collection.Warnings);
    }

    /// <summary>
    /// Ends collection and returns all violations gathered since <see cref="Begin"/>.
    /// Clears the async-local state. Returns an empty list if <see cref="Begin"/> was not called.
    /// </summary>
    internal static IReadOnlyList<AccessibilityViolation> End()
    {
        var collection = _current.Value;
        _current.Value = null;
        if (collection is null)
            return [];

        lock (collection)
            return collection.Violations is { Count: > 0 } list ? list : [];
    }

    private sealed class Collection
    {
        public List<AccessibilityViolation> Violations { get; } = [];
        public int Errors { get; set; }
        public int Warnings { get; set; }
    }
}
