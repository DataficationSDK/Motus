using System.Reflection;
using Motus.Abstractions;
using Motus.Cli.Services;

namespace Motus.Cli.Tests.Services;

[TestClass]
public class TestRunnerTests
{
    #region Test Fixtures (not [TestClass] — only used via reflection by TestRunner)

    public class LifecycleTrackingFixture
    {
        public static List<string> CallLog { get; } = [];

        // Attributes referenced by name in TestRunner lifecycle scanning
        [Microsoft.VisualStudio.TestTools.UnitTesting.TestInitialize]
        public void Init() => CallLog.Add("TestInitialize");

        [Microsoft.VisualStudio.TestTools.UnitTesting.TestCleanup]
        public void Cleanup() => CallLog.Add("TestCleanup");

        public void PassingTest() => CallLog.Add("Test");

        public void FailingTest()
        {
            CallLog.Add("FailingTest");
            throw new InvalidOperationException("intentional failure");
        }
    }

    public class DisposableFixture : IDisposable
    {
        public static bool WasDisposed { get; set; }

        public void SimpleTest() { }

        public void Dispose() => WasDisposed = true;
    }

    public class AsyncDisposableFixture : IAsyncDisposable
    {
        public static bool WasDisposed { get; set; }

        public void SimpleTest() { }

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            return ValueTask.CompletedTask;
        }
    }

    public class FlakyDisconnectFixture
    {
        public static int AttemptCount { get; set; }

        // Throws CdpDisconnectedException only on the first attempt; second attempt passes.
        public void FlakesOnce()
        {
            AttemptCount++;
            if (AttemptCount == 1)
                throw new global::Motus.CdpDisconnectedException();
        }
    }

    public class AlwaysDisconnectsFixture
    {
        public static int AttemptCount { get; set; }

        public void AlwaysFails()
        {
            AttemptCount++;
            throw new global::Motus.CdpDisconnectedException();
        }
    }

    public class TargetClosedFixture
    {
        public static int AttemptCount { get; set; }

        public void FlakesOnce()
        {
            AttemptCount++;
            if (AttemptCount == 1)
                throw new MotusTargetClosedException("page", "target-1", "target closed mid-command");
        }
    }

    public class WrappedDisconnectFixture
    {
        public static int AttemptCount { get; set; }

        // Disconnect exception buried inside an outer exception's chain — retry
        // logic must walk InnerException, not just inspect the top-level type.
        public void FlakesOnce()
        {
            AttemptCount++;
            if (AttemptCount == 1)
                throw new InvalidOperationException(
                    "outer wrapper",
                    new global::Motus.CdpDisconnectedException());
        }
    }

    public class NonRetryableFailureFixture
    {
        public static int AttemptCount { get; set; }

        public void Throws()
        {
            AttemptCount++;
            throw new InvalidOperationException("not transient");
        }
    }

    public class FlakyGenericFailureFixture
    {
        public static int AttemptCount { get; set; }

        // Throws a non-CDP exception on the first attempt, then passes. Used to exercise
        // the flake retry policy, which retries any failure (not just disconnects).
        public void FlakesOnce()
        {
            AttemptCount++;
            if (AttemptCount == 1)
                throw new InvalidOperationException("generic flake");
        }
    }

    public class AlwaysFailsGenericFixture
    {
        public static int AttemptCount { get; set; }

        public void AlwaysFails()
        {
            AttemptCount++;
            throw new InvalidOperationException("always fails");
        }
    }

    public class MethodNameCapturingFixture
    {
        public static string? SeenInInitialize { get; set; }
        public static string? SeenInTest { get; set; }

        [Microsoft.VisualStudio.TestTools.UnitTesting.TestInitialize]
        public async Task Init()
        {
            // Read after an await, as an async MotusTestBase initializer would.
            await Task.Yield();
            SeenInInitialize = global::Motus.TestMethodNameContext.Current;
        }

        public void NamedTest() => SeenInTest = global::Motus.TestMethodNameContext.Current;
    }

    public class QuarantinedFailingFixture
    {
        public void Fails() => throw new InvalidOperationException("quarantined failure");
    }

    public class QuarantinedPassingFixture
    {
        public void Passes() { }
    }

    public class RunTimeSkipFixture
    {
        public static int AttemptCount { get; set; }

        public void Skips()
        {
            AttemptCount++;
            Assert.Inconclusive("not on this platform");
        }

        public void SkipsAfterCountedViolations()
        {
            AccessibilityViolationSink.Add(new AccessibilityViolation(
                "a11y-alt-text", AccessibilityViolationSeverity.Error,
                "Image missing alt text", null, null, null, "img.hero"), counts: true);
            Assert.Inconclusive("not on this platform");
        }
    }

    #endregion

    private static NullReporter CreateReporter() => new();

    private static DiscoveredTest MakeTest(Type type, string methodName)
    {
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)!;
        return new DiscoveredTest(type, method, $"{type.FullName}.{methodName}", false);
    }

    private static DiscoveredTest MakeSkippedTest(Type type, string methodName)
    {
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)!;
        return new DiscoveredTest(type, method, $"{type.FullName}.{methodName}", true);
    }

    private static DiscoveredTest MakeQuarantinedTest(Type type, string methodName)
    {
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)!;
        return new DiscoveredTest(type, method, $"{type.FullName}.{methodName}", false, Quarantined: true);
    }

    [TestMethod]
    public async Task TestInitialize_RunsBeforeEachTest()
    {
        LifecycleTrackingFixture.CallLog.Clear();
        var tests = new List<DiscoveredTest> { MakeTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.PassingTest)) };

        var runner = new TestRunner(1);
        await runner.RunAsync(tests, CreateReporter());

        var initIdx = LifecycleTrackingFixture.CallLog.IndexOf("TestInitialize");
        var testIdx = LifecycleTrackingFixture.CallLog.IndexOf("Test");
        Assert.IsTrue(initIdx >= 0 && initIdx < testIdx,
            $"TestInitialize should run before test. Log: {string.Join(", ", LifecycleTrackingFixture.CallLog)}");
    }

    [TestMethod]
    public async Task TestCleanup_RunsAfterEachTest()
    {
        LifecycleTrackingFixture.CallLog.Clear();
        var tests = new List<DiscoveredTest> { MakeTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.PassingTest)) };

        var runner = new TestRunner(1);
        await runner.RunAsync(tests, CreateReporter());

        var testIdx = LifecycleTrackingFixture.CallLog.IndexOf("Test");
        var cleanupIdx = LifecycleTrackingFixture.CallLog.IndexOf("TestCleanup");
        Assert.IsTrue(testIdx >= 0 && testIdx < cleanupIdx,
            $"TestCleanup should run after test. Log: {string.Join(", ", LifecycleTrackingFixture.CallLog)}");
    }

    [TestMethod]
    public async Task TestCleanup_RunsEvenOnFailure()
    {
        LifecycleTrackingFixture.CallLog.Clear();
        var tests = new List<DiscoveredTest> { MakeTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.FailingTest)) };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter());

        Assert.AreEqual(1, result.Failed);
        CollectionAssert.Contains(LifecycleTrackingFixture.CallLog, "TestCleanup",
            "TestCleanup should run even when the test fails");
    }

    [TestMethod]
    public async Task TestMethodName_IsPublishedToLifecycleAndTest()
    {
        MethodNameCapturingFixture.SeenInInitialize = null;
        MethodNameCapturingFixture.SeenInTest = null;
        var tests = new List<DiscoveredTest> { MakeTest(typeof(MethodNameCapturingFixture), nameof(MethodNameCapturingFixture.NamedTest)) };

        var runner = new TestRunner(1);
        await runner.RunAsync(tests, CreateReporter());

        Assert.AreEqual(nameof(MethodNameCapturingFixture.NamedTest), MethodNameCapturingFixture.SeenInInitialize);
        Assert.AreEqual(nameof(MethodNameCapturingFixture.NamedTest), MethodNameCapturingFixture.SeenInTest);
        Assert.IsNull(global::Motus.TestMethodNameContext.Current, "the name should not outlive the run");
    }

    [TestMethod]
    public async Task Dispose_CalledAfterTest()
    {
        DisposableFixture.WasDisposed = false;
        var tests = new List<DiscoveredTest> { MakeTest(typeof(DisposableFixture), nameof(DisposableFixture.SimpleTest)) };

        var runner = new TestRunner(1);
        await runner.RunAsync(tests, CreateReporter());

        Assert.IsTrue(DisposableFixture.WasDisposed, "IDisposable.Dispose should be called after test");
    }

    [TestMethod]
    public async Task AsyncDispose_CalledAfterTest()
    {
        AsyncDisposableFixture.WasDisposed = false;
        var tests = new List<DiscoveredTest> { MakeTest(typeof(AsyncDisposableFixture), nameof(AsyncDisposableFixture.SimpleTest)) };

        var runner = new TestRunner(1);
        await runner.RunAsync(tests, CreateReporter());

        Assert.IsTrue(AsyncDisposableFixture.WasDisposed, "IAsyncDisposable.DisposeAsync should be called after test");
    }

    [TestMethod]
    public async Task IgnoredTest_IsSkipped()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.PassingTest)),
            MakeSkippedTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.FailingTest)),
        };
        LifecycleTrackingFixture.CallLog.Clear();

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter());

        Assert.AreEqual(1, result.Skipped, "Ignored test should be counted as skipped");
        Assert.AreEqual(1, result.Passed, "Non-ignored test should pass");
        Assert.IsFalse(LifecycleTrackingFixture.CallLog.Contains("FailingTest"),
            "Skipped test method body should not execute");
    }

    [TestMethod]
    public async Task SkippedCount_ReflectedInSummary()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.PassingTest)),
            MakeSkippedTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.FailingTest)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter());

        Assert.AreEqual(2, result.Total);
        Assert.AreEqual(1, result.Skipped);
        Assert.AreEqual(1, result.Passed);
        Assert.AreEqual(0, result.Failed);
    }

    /// <summary>
    /// The audit hook decides from the options in effect, wherever they were set, so violations
    /// it counted fail the test even when the run was given no --a11y at all.
    /// </summary>
    [TestMethod]
    public async Task CountedViolations_FailPassingTest()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(ViolationProducingFixture), nameof(ViolationProducingFixture.TestThatProducesCountedViolations)),
        };

        var reporter = new A11yRecordingReporter();
        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, reporter, a11yMode: null);

        Assert.AreEqual(1, result.Failed,
            "Test should fail when the hook counted violations against it.");
        Assert.AreEqual(0, result.Passed);
        Assert.AreEqual(
            "Accessibility enforcement failed: 1 error-severity and 1 warning-severity violation(s) detected.",
            reporter.Results.Single().ErrorMessage);
        Assert.IsTrue(reporter.ViolationCalls.Count > 0,
            "Violations should be dispatched to IAccessibilityReporter.");
    }

    /// <summary>
    /// Options set in code outrank --a11y, so violations the hook did not count leave the test
    /// passing even under --a11y enforce.
    /// </summary>
    [TestMethod]
    public async Task EnforceFlag_DoesNotOverrideTheHooksDecision()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(ViolationProducingFixture), nameof(ViolationProducingFixture.TestThatProducesViolations)),
        };

        var reporter = new A11yRecordingReporter();
        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, reporter, a11yMode: "enforce");

        Assert.AreEqual(1, result.Passed,
            "Test should pass when the hook counted none of its violations.");
        Assert.IsTrue(reporter.ViolationCalls.Count > 0,
            "Violations should be dispatched to IAccessibilityReporter.");
    }

    /// <summary>
    /// A suite on a Motus that does not report the hook's decision is judged as before: by
    /// --a11y enforce alone, on error-severity violations.
    /// </summary>
    [TestMethod]
    public void WithoutTheHooksDecision_FallsBackToTheA11yFlag()
    {
        IReadOnlyList<AccessibilityViolation> errorAndWarning =
        [
            new("a11y-alt-text", AccessibilityViolationSeverity.Error, "Image missing alt text", null, null, null, null),
            new("a11y-missing-landmark", AccessibilityViolationSeverity.Warning, "No main", null, null, null, null),
        ];
        IReadOnlyList<AccessibilityViolation> warningOnly = [errorAndWarning[1]];

        Assert.AreEqual(
            "Accessibility enforcement failed: 1 error-severity violation(s) detected.",
            TestRunner.AccessibilityFailure(null, errorAndWarning, "enforce"));
        Assert.IsNull(TestRunner.AccessibilityFailure(null, warningOnly, "enforce"));
        Assert.IsNull(TestRunner.AccessibilityFailure(null, errorAndWarning, "warn"));
        Assert.IsNull(TestRunner.AccessibilityFailure(null, errorAndWarning, null));
    }

    [TestMethod]
    public async Task WarnMode_DoesNotFailPassingTestWithViolations()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(ViolationProducingFixture), nameof(ViolationProducingFixture.TestThatProducesViolations)),
        };

        var reporter = new A11yRecordingReporter();
        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, reporter, a11yMode: "warn");

        Assert.AreEqual(0, result.Failed,
            "Test should not fail in warn mode even with Error-severity violations.");
        Assert.AreEqual(1, result.Passed);
        Assert.IsTrue(reporter.ViolationCalls.Count > 0,
            "Violations should still be dispatched in warn mode.");
    }

    [TestMethod]
    public async Task NoA11yMode_DoesNotFailPassingTestWithViolations()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(ViolationProducingFixture), nameof(ViolationProducingFixture.TestThatProducesViolations)),
        };

        var reporter = new A11yRecordingReporter();
        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, reporter, a11yMode: null);

        Assert.AreEqual(1, result.Passed,
            "Without a11y mode, violations should not affect test results.");
    }

    public class ViolationProducingFixture
    {
        public void TestThatProducesViolations()
        {
            // Simulate what the AccessibilityAuditHook does during test execution
            AccessibilityViolationSink.Add(new AccessibilityViolation(
                "a11y-alt-text", AccessibilityViolationSeverity.Error,
                "Image missing alt text", null, null, null, "img.hero"));
        }

        public void TestThatProducesCountedViolations()
        {
            // As the hook does in Enforce mode, where it counts errors and, by default, warnings
            AccessibilityViolationSink.Add(new AccessibilityViolation(
                "a11y-alt-text", AccessibilityViolationSeverity.Error,
                "Image missing alt text", null, null, null, "img.hero"), counts: true);
            AccessibilityViolationSink.Add(new AccessibilityViolation(
                "a11y-missing-landmark", AccessibilityViolationSeverity.Warning,
                "Page has no main landmark", null, null, null, null), counts: true);
        }
    }

    [TestMethod]
    public async Task Retries_OnCdpDisconnect_PassesOnSecondAttempt()
    {
        FlakyDisconnectFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(FlakyDisconnectFixture), nameof(FlakyDisconnectFixture.FlakesOnce)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null, maxRetries: 2);

        Assert.AreEqual(1, result.Passed, "Test should be reported as passing after retry succeeded.");
        Assert.AreEqual(0, result.Failed);
        Assert.AreEqual(2, FlakyDisconnectFixture.AttemptCount,
            "Test should have been invoked exactly twice: 1 initial attempt + 1 retry.");
    }

    [TestMethod]
    public async Task Retries_OnMotusTargetClosedException_PassesOnSecondAttempt()
    {
        TargetClosedFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(TargetClosedFixture), nameof(TargetClosedFixture.FlakesOnce)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null, maxRetries: 2);

        Assert.AreEqual(1, result.Passed);
        Assert.AreEqual(2, TargetClosedFixture.AttemptCount);
    }

    [TestMethod]
    public async Task Retries_WhenDisconnectIsWrappedInOuterException()
    {
        WrappedDisconnectFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(WrappedDisconnectFixture), nameof(WrappedDisconnectFixture.FlakesOnce)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null, maxRetries: 2);

        Assert.AreEqual(1, result.Passed,
            "Retry must inspect InnerException, not just the top-level exception type.");
        Assert.AreEqual(2, WrappedDisconnectFixture.AttemptCount);
    }

    [TestMethod]
    public async Task DoesNotRetry_WhenFailureIsNotTransient()
    {
        NonRetryableFailureFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(NonRetryableFailureFixture), nameof(NonRetryableFailureFixture.Throws)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null, maxRetries: 5);

        Assert.AreEqual(0, result.Passed);
        Assert.AreEqual(1, result.Failed);
        Assert.AreEqual(1, NonRetryableFailureFixture.AttemptCount,
            "Non-transient failures must not be retried — would mask real test bugs.");
    }

    [TestMethod]
    public async Task ExhaustsRetries_OnPersistentDisconnect()
    {
        AlwaysDisconnectsFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(AlwaysDisconnectsFixture), nameof(AlwaysDisconnectsFixture.AlwaysFails)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null, maxRetries: 2);

        Assert.AreEqual(0, result.Passed);
        Assert.AreEqual(1, result.Failed);
        Assert.AreEqual(3, AlwaysDisconnectsFixture.AttemptCount,
            "On a persistent disconnect, runner must invoke the test exactly maxRetries+1 times.");
    }

    [TestMethod]
    public async Task DefaultRetries_IsZero()
    {
        AlwaysDisconnectsFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(AlwaysDisconnectsFixture), nameof(AlwaysDisconnectsFixture.AlwaysFails)),
        };

        var runner = new TestRunner(1);
        // Don't pass maxRetries — verify the default is 0 (no retries).
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null);

        Assert.AreEqual(1, result.Failed);
        Assert.AreEqual(1, AlwaysDisconnectsFixture.AttemptCount,
            "Default behaviour with no --retries flag must be a single attempt.");
    }

    [TestMethod]
    public async Task FlakePolicy_FailThenPass_IsReportedFlaky()
    {
        FlakyGenericFailureFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(FlakyGenericFailureFixture), nameof(FlakyGenericFailureFixture.FlakesOnce)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null,
            maxRetries: 2, retryPolicy: RetryPolicy.Flake);

        Assert.AreEqual(1, result.Passed, "A test that passes on retry should be passing overall.");
        Assert.AreEqual(0, result.Failed);
        Assert.AreEqual(1, result.Flaky, "Passing only after a retry should be classified flaky.");
        Assert.AreEqual(2, FlakyGenericFailureFixture.AttemptCount,
            "Flake policy must retry a generic (non-CDP) failure.");
    }

    [TestMethod]
    public async Task TransientPolicy_GenericFailure_IsNotRetriedOrFlaky()
    {
        FlakyGenericFailureFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(FlakyGenericFailureFixture), nameof(FlakyGenericFailureFixture.FlakesOnce)),
        };

        var runner = new TestRunner(1);
        // Default policy is transient: a non-disconnect failure must not be retried.
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null,
            maxRetries: 2, retryPolicy: RetryPolicy.Transient);

        Assert.AreEqual(1, result.Failed);
        Assert.AreEqual(0, result.Flaky);
        Assert.AreEqual(1, FlakyGenericFailureFixture.AttemptCount,
            "Transient policy must not retry a generic failure.");
    }

    [TestMethod]
    public async Task FlakePolicy_AlwaysFails_IsHardFailureNotFlaky()
    {
        AlwaysFailsGenericFixture.AttemptCount = 0;
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(AlwaysFailsGenericFixture), nameof(AlwaysFailsGenericFixture.AlwaysFails)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null,
            maxRetries: 2, retryPolicy: RetryPolicy.Flake);

        Assert.AreEqual(1, result.Failed);
        Assert.AreEqual(0, result.Flaky, "A test that never passes is a hard failure, not flaky.");
        Assert.AreEqual(3, AlwaysFailsGenericFixture.AttemptCount,
            "Flake policy must exhaust maxRetries+1 attempts before giving up.");
    }

    [TestMethod]
    public async Task FlakePolicy_PassesFirstTry_IsNotFlaky()
    {
        LifecycleTrackingFixture.CallLog.Clear();
        var tests = new List<DiscoveredTest>
        {
            MakeTest(typeof(LifecycleTrackingFixture), nameof(LifecycleTrackingFixture.PassingTest)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null,
            maxRetries: 2, retryPolicy: RetryPolicy.Flake);

        Assert.AreEqual(1, result.Passed);
        Assert.AreEqual(0, result.Flaky, "A clean first-attempt pass is not flaky.");
    }

    [TestMethod]
    public async Task QuarantinedFailingTest_DoesNotGateRun()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeQuarantinedTest(typeof(QuarantinedFailingFixture), nameof(QuarantinedFailingFixture.Fails)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter());

        Assert.AreEqual(0, result.Failed, "A quarantined failure must not count as failed.");
        Assert.AreEqual(0, result.Passed);
        Assert.AreEqual(1, result.Quarantined);
        Assert.AreEqual(1, result.Total);
    }

    [TestMethod]
    public async Task QuarantinedPassingTest_IsBucketedQuarantined()
    {
        var tests = new List<DiscoveredTest>
        {
            MakeQuarantinedTest(typeof(QuarantinedPassingFixture), nameof(QuarantinedPassingFixture.Passes)),
        };

        var runner = new TestRunner(1);
        var result = await runner.RunAsync(tests, CreateReporter());

        Assert.AreEqual(1, result.Quarantined);
        Assert.AreEqual(0, result.Passed, "A quarantined test occupies only the quarantined bucket.");
        Assert.AreEqual(0, result.Failed);
    }

    /// <summary>
    /// A test that skips itself while it runs, here through Assert.Inconclusive, neither passes nor
    /// fails: it is counted as skipped and reported with its reason. It used to fail the run.
    /// </summary>
    [TestMethod]
    public async Task RunTimeSkip_IsCountedSkipped_AndReportedWithItsReason()
    {
        var reporter = new A11yRecordingReporter();

        var result = await new TestRunner(1).RunAsync([MakeTest(typeof(RunTimeSkipFixture), nameof(RunTimeSkipFixture.Skips))], reporter);

        Assert.AreEqual(1, result.Skipped);
        Assert.AreEqual(0, result.Passed);
        Assert.AreEqual(0, result.Failed);
        Assert.AreEqual(1, result.Total);
        var reported = reporter.Results.Single();
        Assert.IsTrue(reported.Skipped);
        Assert.IsFalse(reported.Passed);
        Assert.AreEqual("Assert.Inconclusive failed. not on this platform", reported.SkipReason);
        Assert.IsNull(reported.ErrorMessage);
        Assert.IsNull(reported.StackTrace);
    }

    [TestMethod]
    public async Task RunTimeSkip_IsNotRetried_OrFlaky()
    {
        RunTimeSkipFixture.AttemptCount = 0;

        var result = await new TestRunner(1).RunAsync(
            [MakeTest(typeof(RunTimeSkipFixture), nameof(RunTimeSkipFixture.Skips))], CreateReporter(),
            a11yMode: null, enforcePerfBudget: false, coverageReporters: null,
            maxRetries: 2, retryPolicy: RetryPolicy.Flake);

        Assert.AreEqual(1, RunTimeSkipFixture.AttemptCount, "a skip would skip again, so it is not retried");
        Assert.AreEqual(1, result.Skipped);
        Assert.AreEqual(0, result.Flaky);
        Assert.AreEqual(0, result.Failed);
    }

    [TestMethod]
    public async Task RunTimeSkip_IsNotFailedByCountedViolations()
    {
        var reporter = new A11yRecordingReporter();

        var result = await new TestRunner(1).RunAsync(
            [MakeTest(typeof(RunTimeSkipFixture), nameof(RunTimeSkipFixture.SkipsAfterCountedViolations))], reporter, a11yMode: "enforce");

        Assert.AreEqual(1, result.Skipped);
        Assert.AreEqual(0, result.Failed);
        Assert.AreEqual(1, reporter.ViolationCalls.Count, "the violations are still reported");
    }

    [TestMethod]
    public async Task QuarantinedRunTimeSkip_IsCountedSkipped()
    {
        var reporter = new A11yRecordingReporter();

        var result = await new TestRunner(1).RunAsync([MakeQuarantinedTest(typeof(RunTimeSkipFixture), nameof(RunTimeSkipFixture.Skips))], reporter);

        Assert.AreEqual(1, result.Skipped);
        Assert.AreEqual(0, result.Quarantined, "quarantine keeps an outcome from gating the run, and a skip has none");
        Assert.IsFalse(reporter.Results.Single().Quarantined);
    }

    private sealed class NullReporter : IReporter
    {
        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Task.CompletedTask;
        public Task OnTestStartAsync(TestInfo test) => Task.CompletedTask;
        public Task OnTestEndAsync(TestInfo test, Motus.Abstractions.TestResult result) => Task.CompletedTask;
        public Task OnTestRunEndAsync(TestRunSummary summary) => Task.CompletedTask;
    }

    private sealed class A11yRecordingReporter : IReporter, IAccessibilityReporter
    {
        internal List<(string RuleId, string TestName)> ViolationCalls { get; } = [];
        internal List<Motus.Abstractions.TestResult> Results { get; } = [];

        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Task.CompletedTask;
        public Task OnTestStartAsync(TestInfo test) => Task.CompletedTask;

        public Task OnTestEndAsync(TestInfo test, Motus.Abstractions.TestResult result)
        {
            Results.Add(result);
            return Task.CompletedTask;
        }

        public Task OnTestRunEndAsync(TestRunSummary summary) => Task.CompletedTask;

        public Task OnAccessibilityViolationAsync(AccessibilityViolation violation, TestInfo test)
        {
            ViolationCalls.Add((violation.RuleId, test.TestName));
            return Task.CompletedTask;
        }
    }
}
