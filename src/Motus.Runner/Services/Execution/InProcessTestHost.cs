using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace Motus.Runner.Services.Execution;

/// <summary>
/// Runs the tests of an assembly loaded into this process, by reflection. The test host process
/// runs one of these for the assembly it was started for, and the runners' own tests use one
/// directly.
/// </summary>
internal sealed class InProcessTestHost : ITestAssemblyHost
{
    private readonly Assembly _assembly;
    private readonly ConcurrentDictionary<string, DiscoveredTestCase> _cases = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Type, Lazy<Task<TestClassSetupException?>>> _classSetups = new();
    private readonly ConcurrentDictionary<Type, bool> _nunitClasses = new();
    private readonly SharedTestClasses _sharedClasses;
    private readonly Action<string> _log;
    private Task<TestHostFailure?>? _initialization;

    /// <param name="log">Told about class, fixture and assembly cleanup that throws, which no test's
    /// outcome carries.</param>
    public InProcessTestHost(Assembly assembly, IEnumerable<DiscoveredTestCase>? cases = null, Action<string>? log = null)
    {
        _assembly = assembly;
        _log = log ?? (_ => { });
        _sharedClasses = new SharedTestClasses(assembly, _log);
        if (cases is not null)
        {
            foreach (var testCase in cases)
                _cases[testCase.Id] = testCase;
        }
    }

    public async Task<TestHostFailure?> InitializeAsync(IReadOnlyCollection<string>? plannedTestIds = null, CancellationToken cancellationToken = default)
    {
        // Runs once. A later call, or one made while it runs, gets the same result, so that an
        // [AssemblyInitialize] that threw is never taken for one that succeeded.
        var initialization = new TaskCompletionSource<TestHostFailure?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _initialization, initialization.Task, null) is { } existing)
            return await existing;

        try
        {
            initialization.SetResult(await InitializeOnceAsync(plannedTestIds));
        }
        catch (Exception ex)
        {
            initialization.SetException(ex);
        }

        return await initialization.Task;
    }

    private async Task<TestHostFailure?> InitializeOnceAsync(IReadOnlyCollection<string>? plannedTestIds)
    {
        if (plannedTestIds is not null)
            _sharedClasses.Plan(plannedTestIds.Select(id => _cases.GetValueOrDefault(id)).OfType<DiscoveredTestCase>());

        try
        {
            // [AssemblyInitialize] is a static method that takes TestContext
            // Look across all types in the assembly for it
            foreach (var type in _assembly.GetExportedTypes())
            {
                foreach (var method in StaticMethodsWith(type, "AssemblyInitializeAttribute", BindingFlags.Public | BindingFlags.Static))
                    await TestCaseInvoker.InvokeStaticAsync(method, type);
            }

            return null;
        }
        catch (Exception ex)
        {
            return new TestHostFailure(ex.InnerException?.Message ?? ex.Message, ex.InnerException?.StackTrace ?? ex.StackTrace);
        }
    }

    public Task<TestCaseReport> RunAsync(string testId, string fullName, CancellationToken cancellationToken = default)
    {
        // By name first: after a rebuild that removed or reordered a [DataRow], an old row id can
        // point at a different row, while a name that matches one case is that case. The id settles
        // what the name can't: rows whose names change on every read of their data source.
        var named = _cases.Values.Where(c => c.FullName == fullName).Take(2).ToList();
        if (named.Count == 1)
            return RunAsync(named[0], cancellationToken);

        // A case whose name never changes but no longer matches is not the case that was listed:
        // a [DataRow] that moved up after one before it was removed, say.
        if (_cases.TryGetValue(testId, out var testCase))
        {
            if (!testCase.ConstantName || testCase.FullName == fullName)
                return RunAsync(testCase, cancellationToken);

            return Task.FromResult(TestCaseReport.NotRun(fullName,
                $"Test {fullName} is no longer in {_assembly.GetName().Name}: its data rows have changed since the tests were listed. "
                + "Load the tests again to run the current ones."));
        }

        return Task.FromResult(TestCaseReport.NotRun(fullName, DescribeMissing(testId, fullName)));
    }

    private string DescribeMissing(string testId, string fullName)
    {
        if (TestCaseExpander.TryParseRowId(testId, out var methodId, out var sourceIndex, out var rowIndex))
        {
            var rows = _cases.Values.Count(c => TestCaseExpander.TryParseRowId(c.Id, out var m, out var s, out _)
                                                && m == methodId && s == sourceIndex);
            if (rows > 0 || _cases.Values.Any(c => c.Id.StartsWith(methodId, StringComparison.Ordinal)))
            {
                return $"Test {fullName} was not run: it was row {rowIndex + 1} of its data source, "
                    + $"which now returns {rows} row(s).";
            }
        }

        return $"Test {fullName} was not found in {_assembly.GetName().Name}. It may have been renamed or removed.";
    }

    /// <summary>Runs <paramref name="testCase"/> once, collecting what the sinks gathered while it ran.</summary>
    public async Task<TestCaseReport> RunAsync(DiscoveredTestCase testCase, CancellationToken cancellationToken = default)
    {
        // The tests of an NUnit fixture share its instance, and those of an xUnit collection its
        // fixtures, so they run one at a time.
        var shared = _sharedClasses.For(testCase.TestClass);
        if (shared is not null)
            await shared.Gate.WaitAsync(CancellationToken.None);

        TestCaseRunResult run;
        JsonElement? violations, metrics, coverage, accessibilityEnforcement;
        NUnitTestContext? nunitContext = null;
        try
        {
            // An NUnit test reads its name and, in [TearDown], its outcome from NUnit's TestContext.
            if (_nunitClasses.GetOrAdd(testCase.TestClass, type => TestCaseDiscovery.KindOf(type) == TestClassKind.NUnit))
                nunitContext = NUnitTestContext.TryEnter(testCase.TestClass, testCase.TestMethod);

            MotusInterop.BeginCollecting();

            run = await TestCaseInvoker.RunAsync(
                testCase.TestClass,
                testCase.TestMethod,
                testCase.Arguments,
                DisplayNameOf(testCase),
                beforeInstance: shared is not null ? null : () => SetUpClassAsync(testCase.TestClass),
                cancellationToken: cancellationToken,
                createInstance: shared is null ? null : shared.CreateInstanceAsync,
                disposeInstance: shared?.DisposesInstance ?? true,
                onOutcome: nunitContext is null ? null : nunitContext.SetOutcome);

            // Read after the test and its cleanup have run, and before the collection ends, which
            // clears it.
            accessibilityEnforcement = MotusInterop.AccessibilityEnforcement();
            (violations, metrics, coverage) = MotusInterop.EndCollecting();

            if (shared is not null)
                await _sharedClasses.CompleteAsync(shared, testCase);
        }
        finally
        {
            nunitContext?.Dispose();
            shared?.Gate.Release();
        }

        return new TestCaseReport(
            testCase.FullName,
            run.Failure is null && !run.Skipped,
            run.Duration.TotalMilliseconds,
            run.Skipped ? run.SkipReason : run.Failure?.Message,
            run.Failure?.StackTrace,
            MotusInterop.IsBrowserLost(run.Failure),
            violations,
            metrics,
            coverage)
        {
            AccessibilityEnforcement = accessibilityEnforcement,
            Skipped = run.Skipped,
        };
    }

    /// <summary>
    /// Runs the class's <c>[ClassInitialize]</c> and static <c>[OneTimeSetUp]</c> methods before its
    /// first test, and throws for this test and every later one of the class when they failed, as
    /// MSTest and NUnit fail each test of the class. Tests that reach it while it runs wait for it.
    /// </summary>
    private async Task SetUpClassAsync(Type testClass)
    {
        var setup = _classSetups.GetOrAdd(testClass, type => new Lazy<Task<TestClassSetupException?>>(() => RunClassSetupAsync(type)));
        if (await setup.Value is { } failure)
            throw failure;
    }

    private static async Task<TestClassSetupException?> RunClassSetupAsync(Type type)
    {
        foreach (var method in StaticMethodsWith(type, "ClassInitializeAttribute", LifecycleFlags))
        {
            try
            {
                await TestCaseInvoker.InvokeStaticAsync(method, type);
            }
            catch (Exception ex)
            {
                var inner = TestCaseInvoker.Unwrap(ex);
                return new TestClassSetupException(
                    $"Class Initialization method {method.DeclaringType?.FullName}.{method.Name} threw exception. {inner.GetType().FullName}: {inner.Message}.",
                    inner);
            }
        }

        foreach (var method in StaticMethodsWith(type, "OneTimeSetUpAttribute", LifecycleFlags))
        {
            try
            {
                await TestCaseInvoker.InvokeStaticAsync(method, type);
            }
            catch (Exception ex)
            {
                return TestClassSetupException.ForOneTimeSetUp(TestCaseInvoker.Unwrap(ex));
            }
        }

        return null;
    }

    public async Task CleanupAsync(CancellationToken cancellationToken = default)
    {
        // Tear down the NUnit fixtures and xUnit fixtures still set up: all of them when the run
        // did not say which tests it would ask for.
        await _sharedClasses.CleanupAsync();

        // Run [ClassCleanup] / [OneTimeTearDown] for each class that ran a test
        foreach (var type in _classSetups.Keys.ToList())
        {
            if (!_classSetups.TryRemove(type, out _))
                continue;

            try
            {
                await RunStaticLifecycleMethodsAsync(type, "ClassCleanupAttribute");
                await RunStaticLifecycleMethodsAsync(type, "OneTimeTearDownAttribute");
            }
            catch (Exception ex)
            {
                _log($"ClassCleanup failed for {type.FullName}: {ex.InnerException?.Message ?? ex.Message}");
            }
        }

        // Run [AssemblyCleanup], which is where suites close their browsers
        try
        {
            foreach (var type in _assembly.GetExportedTypes())
            {
                foreach (var method in StaticMethodsWith(type, "AssemblyCleanupAttribute", BindingFlags.Public | BindingFlags.Static))
                    await TestCaseInvoker.InvokeStaticAsync(method, type);
            }
        }
        catch (Exception ex)
        {
            _log($"AssemblyCleanup failed for {_assembly.GetName().Name}: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The test case's name without its class, such as <c>SignsIn ("owner")</c>.</summary>
    private static string DisplayNameOf(DiscoveredTestCase testCase)
    {
        var prefix = testCase.TestClass.FullName + ".";
        return testCase.FullName.StartsWith(prefix, StringComparison.Ordinal) ? testCase.FullName[prefix.Length..] : testCase.TestMethod.Name;
    }

    private const BindingFlags LifecycleFlags = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;

    private static async Task RunStaticLifecycleMethodsAsync(Type type, string attributeName)
    {
        foreach (var method in StaticMethodsWith(type, attributeName, LifecycleFlags))
            await TestCaseInvoker.InvokeStaticAsync(method, type);
    }

    private static IEnumerable<MethodInfo> StaticMethodsWith(Type type, string attributeName, BindingFlags flags)
        => type.GetMethods(flags).Where(m => m.GetCustomAttributes(true).Any(a => a.GetType().Name == attributeName));
}
