using System.Reflection;
using Motus.Abstractions;

namespace Motus.Tests.Accessibility;

[TestClass]
public class AccessibilityEnforcementTests
{
    private static AccessibilityViolation Violation(AccessibilityViolationSeverity severity, string ruleId = "rule") =>
        new(ruleId, severity, $"{ruleId} message", null, null, null, null);

    [TestMethod]
    [DataRow(AccessibilityMode.Enforce, true, AccessibilityViolationSeverity.Error, true)]
    [DataRow(AccessibilityMode.Enforce, true, AccessibilityViolationSeverity.Warning, true)]
    [DataRow(AccessibilityMode.Enforce, false, AccessibilityViolationSeverity.Error, true)]
    [DataRow(AccessibilityMode.Enforce, false, AccessibilityViolationSeverity.Warning, false)]
    [DataRow(AccessibilityMode.Enforce, true, AccessibilityViolationSeverity.Info, false)]
    [DataRow(AccessibilityMode.Warn, true, AccessibilityViolationSeverity.Error, false)]
    [DataRow(AccessibilityMode.Warn, true, AccessibilityViolationSeverity.Warning, false)]
    [DataRow(AccessibilityMode.Off, true, AccessibilityViolationSeverity.Error, false)]
    public void Counts_FollowsModeAndIncludeWarnings(
        AccessibilityMode mode, bool includeWarnings, AccessibilityViolationSeverity severity, bool expected)
    {
        var options = new AccessibilityOptions { Enable = true, Mode = mode, IncludeWarnings = includeWarnings };

        Assert.AreEqual(expected, AccessibilityEnforcement.Counts(options, Violation(severity)));
    }

    [TestMethod]
    public void Counts_DefaultOptions_EnforceErrorsAndWarnings()
    {
        var options = new AccessibilityOptions { Enable = true };

        Assert.IsTrue(AccessibilityEnforcement.Counts(options, Violation(AccessibilityViolationSeverity.Error)));
        Assert.IsTrue(AccessibilityEnforcement.Counts(options, Violation(AccessibilityViolationSeverity.Warning)));
    }

    [TestMethod]
    [DataRow(1, 0, "Accessibility enforcement failed: 1 error-severity violation(s) detected.")]
    [DataRow(0, 2, "Accessibility enforcement failed: 2 warning-severity violation(s) detected.")]
    [DataRow(1, 2, "Accessibility enforcement failed: 1 error-severity and 2 warning-severity violation(s) detected.")]
    public void FailureMessage_NamesTheCountsBySeverity(int errors, int warnings, string expected)
    {
        Assert.AreEqual(expected, AccessibilityEnforcement.FailureMessage(errors, warnings));
    }

    [TestMethod]
    public void FailureMessage_ForViolations_ListsEachOne()
    {
        var message = AccessibilityEnforcement.FailureMessage(
        [
            new AccessibilityViolation("a11y-alt-text", AccessibilityViolationSeverity.Error, "No alt text", null, null, null, "img.hero"),
            Violation(AccessibilityViolationSeverity.Warning, "a11y-missing-landmark"),
        ]);

        StringAssert.StartsWith(message, "Accessibility enforcement failed: 1 error-severity and 1 warning-severity violation(s) detected.");
        StringAssert.Contains(message, "[Error] a11y-alt-text: No alt text (img.hero)");
        StringAssert.Contains(message, "[Warning] a11y-missing-landmark: a11y-missing-landmark message");
    }

    [TestMethod]
    public void TakeCounted_ReturnsWhatWasRecordedForThatContextOnce()
    {
        var context = NewContextKey();
        var other = NewContextKey();
        AccessibilityEnforcement.Record(context, Violation(AccessibilityViolationSeverity.Error, "a"));
        AccessibilityEnforcement.Record(context, Violation(AccessibilityViolationSeverity.Warning, "b"));

        var counted = AccessibilityEnforcement.TakeCounted(context);

        CollectionAssert.AreEqual(new[] { "a", "b" }, counted.Select(v => v.RuleId).ToArray());
        Assert.AreEqual(0, AccessibilityEnforcement.TakeCounted(context).Count, "each violation is reported once");
        Assert.AreEqual(0, AccessibilityEnforcement.TakeCounted(other).Count, "contexts keep their own");
    }

    [TestMethod]
    public void Sink_Enforcement_CountsOnlyWhatTheHookSaidCounts()
    {
        AccessibilityViolationSink.Begin();
        try
        {
            Assert.IsTrue(AccessibilityViolationSink.IsCollecting);
            AccessibilityViolationSink.Add(Violation(AccessibilityViolationSeverity.Error), counts: true);
            AccessibilityViolationSink.Add(Violation(AccessibilityViolationSeverity.Warning), counts: true);
            AccessibilityViolationSink.Add(Violation(AccessibilityViolationSeverity.Error), counts: false);

            Assert.AreEqual(new AccessibilityEnforcementResult(1, 1), AccessibilityViolationSink.Enforcement());
        }
        finally
        {
            Assert.AreEqual(3, AccessibilityViolationSink.End().Count, "every violation is still reported");
        }

        Assert.IsFalse(AccessibilityViolationSink.IsCollecting);
        Assert.IsNull(AccessibilityViolationSink.Enforcement(), "no decision outside a collection");
    }

    /// <summary>A context that stands only as a key: nothing on it is ever called.</summary>
    private static IBrowserContext NewContextKey() => DispatchProxy.Create<IBrowserContext, UnusedProxy>();

    public class UnusedProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }
}
