using System.Diagnostics;
using System.Reflection;

namespace Motus.Runner.Services.Execution;

/// <summary>
/// The outcome of one test case run by <see cref="TestCaseInvoker"/>.
/// </summary>
/// <param name="Failure">The exception that failed the test, or null when it passed or was skipped.</param>
/// <param name="Duration">The time from creating the test instance to the end of the test method,
/// not counting cleanup.</param>
internal sealed record TestCaseRunResult(Exception? Failure, TimeSpan Duration)
{
    /// <summary>
    /// True when the test skipped itself while it ran, through <c>Assert.Inconclusive</c>,
    /// <c>Assert.Ignore</c> or an assumption that did not hold, and its cleanup did not then fail it.
    /// </summary>
    public bool Skipped { get; init; }

    /// <summary>The reason a skipped test gave.</summary>
    public string? SkipReason { get; init; }
}

/// <summary>
/// A test that failed in its cleanup, alone or on top of its own failure, with the messages of both
/// so that neither is lost. The first underlying exception is the inner one, which is what a lost
/// browser is recognized by.
/// </summary>
internal sealed class TestCleanupException(string message, string? stackTrace, Exception inner) : Exception(message, inner)
{
    public override string? StackTrace => stackTrace;
}

/// <summary>
/// Runs one test case by reflection the way its framework would: creates the instance, gives an
/// MSTest test its <c>TestContext</c>, runs setup base class first, runs the test with its data
/// row, then runs cleanup derived class first. Shared by <c>motus run</c> and the visual runner.
/// </summary>
internal static class TestCaseInvoker
{
    /// <summary>
    /// Runs <paramref name="testMethod"/> on a new instance of <paramref name="testClass"/>.
    /// </summary>
    /// <param name="testClass">The class to create the test instance from.</param>
    /// <param name="testMethod">The test method.</param>
    /// <param name="arguments">The data row to call it with, or null for a test without one.</param>
    /// <param name="displayName">The test case's name, reported as MSTest's <c>TestDisplayName</c>.</param>
    /// <param name="beforeInstance">Runs first, inside the test, so a failure fails the test. Used for
    /// <c>[ClassInitialize]</c>.</param>
    /// <param name="cancellationToken">Cancels the token MSTest tests read from their <c>TestContext</c>.</param>
    /// <param name="createInstance">Builds or hands over the test instance, for a class whose framework
    /// does not build it with a parameterless constructor or a <c>TestContext</c>: an NUnit fixture
    /// whose tests share one instance, or an xUnit class that takes its fixtures. A failure fails the test.</param>
    /// <param name="disposeInstance">False when the instance outlives the test, as a shared NUnit
    /// fixture does, so that the test does not dispose it.</param>
    /// <param name="onOutcome">Told the exception the test ended with, null when it ended without one,
    /// before its cleanup methods run, so that a framework's context can show the outcome to them.</param>
    /// <remarks>
    /// A test fails when its cleanup methods or its <c>Dispose</c> throw, as it does under MSTest,
    /// NUnit and xUnit, and each cleanup method still runs after an earlier one throws.
    /// </remarks>
    public static async Task<TestCaseRunResult> RunAsync(
        Type testClass,
        MethodInfo testMethod,
        object?[]? arguments,
        string? displayName,
        Func<Task>? beforeInstance = null,
        CancellationToken cancellationToken = default,
        Func<Task<object>>? createInstance = null,
        bool disposeInstance = true,
        Action<Exception?>? onOutcome = null)
    {
        var testCase = new TestCaseContext(testClass, testMethod, displayName, arguments);
        using var cancellation = cancellationToken.Register(() => testCase.CancellationTokenSource.Cancel());

        var sw = Stopwatch.StartNew();
        object? instance = null;
        object? context = null;
        Type? contextType = null;
        Exception? ended = null;
        var cleanupFailures = new List<(Exception Exception, string Message)>();

        // Publish the test method name so MotusTestBase can resolve per-method attributes
        // (e.g. [PerformanceBudget]) and name failure artifacts without a TestContext
        MotusInterop.SetTestMethodName(testMethod.Name);
        try
        {
            if (beforeInstance is not null)
                await beforeInstance();

            contextType = FindTestContextType(testClass);
            if (contextType is not null)
                context = MSTestContextFactory.TryCreate(contextType, testCase);

            instance = createInstance is not null ? await createInstance() : CreateInstance(testClass, context);
            if (context is not null)
            {
                AssignTestContext(instance, context);
                MSTestContextFactory.SetCurrent(contextType!, context);
            }

            // xUnit's IAsyncLifetime, which a test class uses for setup it has to await.
            await InitializeLifetimeAsync(instance);

            // [TestInitialize] / NUnit [SetUp], base class first
            await RunInstanceHooksAsync(instance, testClass, "TestInitializeAttribute", baseFirst: true);
            await RunInstanceHooksAsync(instance, testClass, "SetUpAttribute", baseFirst: true);

            await InvokeAsync(testMethod, instance, BindArguments(testMethod, arguments));

            testCase.Outcome = TestCaseOutcome.Passed;
        }
        catch (Exception ex)
        {
            ended = Unwrap(ex);
            testCase.Outcome = FrameworkOutcomes.IsPass(ended) ? TestCaseOutcome.Passed
                : FrameworkOutcomes.IsSkip(ended) ? TestCaseOutcome.Inconclusive
                : TestCaseOutcome.Failed;
            if (context is not null)
                MSTestContextFactory.SetException(context, ended);
        }
        finally
        {
            sw.Stop();

            onOutcome?.Invoke(ended);

            if (instance is not null)
            {
                // [TestCleanup] / NUnit [TearDown], derived class first so that a derived cleanup
                // still has what the base class set up. Each one runs even if an earlier one threw,
                // so a base class that releases a browser context always gets to.
                await RunCleanupHooksAsync(instance, testClass, "TestCleanupAttribute", cleanupFailures);
                await RunCleanupHooksAsync(instance, testClass, "TearDownAttribute", cleanupFailures);

                try
                {
                    if (disposeInstance)
                        await DisposeInstanceAsync(instance);
                }
                catch (Exception ex)
                {
                    var inner = Unwrap(ex);
                    cleanupFailures.Add((inner, DescribeDisposeFailure(testClass, inner)));
                }
            }

            if (context is not null)
                MSTestContextFactory.SetCurrent(contextType!, null);
            MotusInterop.ClearTestMethodName();
        }

        return Conclude(ended, cleanupFailures, sw.Elapsed);
    }

    /// <summary>
    /// Sorts what the test ended with by what its framework means by it, then fails the test if a
    /// cleanup method threw: a passed or skipped test with the cleanup's failure, a failed one with
    /// its own failure followed by the cleanup's.
    /// </summary>
    private static TestCaseRunResult Conclude(Exception? ended, List<(Exception Exception, string Message)> cleanupFailures, TimeSpan duration)
    {
        var passed = ended is null || FrameworkOutcomes.IsPass(ended);
        var skipped = !passed && FrameworkOutcomes.IsSkip(ended!);
        var skipReason = skipped ? ended!.Message.Trim() : null;

        if (cleanupFailures.Count == 0)
        {
            return passed ? new TestCaseRunResult(null, duration)
                : skipped ? new TestCaseRunResult(null, duration) { Skipped = true, SkipReason = skipReason }
                : new TestCaseRunResult(ended, duration);
        }

        var failed = !passed && !skipped;
        var messages = new List<string>();
        if (failed)
            messages.Add(ended!.Message);
        else if (skipped)
            messages.Add(skipReason!);
        messages.AddRange(cleanupFailures.Select(f => f.Message));

        var stackTraces = new List<string?>();
        if (failed)
            stackTraces.Add(ended!.StackTrace);
        stackTraces.AddRange(cleanupFailures.Select(f => f.Exception.StackTrace));
        var stackTrace = string.Join(Environment.NewLine, stackTraces.Where(s => !string.IsNullOrEmpty(s)));

        var cause = failed ? ended! : cleanupFailures[0].Exception;
        return new TestCaseRunResult(
            new TestCleanupException(string.Join(Environment.NewLine, messages), stackTrace.Length > 0 ? stackTrace : null, cause),
            duration);
    }

    /// <summary>What a failing cleanup method is reported as, worded as its framework words it.</summary>
    private static string DescribeCleanupFailure(MethodInfo method, string attributeName, Exception exception)
        => attributeName == "TearDownAttribute"
            ? $"TearDown : {FrameworkOutcomes.Describe(exception, " : ")}"
            : $"TestCleanup method {method.DeclaringType?.FullName}.{method.Name} threw exception. {FrameworkOutcomes.Describe(exception, ": ")}.";

    /// <summary>What a failing <c>Dispose</c> of the test instance is reported as, worded as its framework words it.</summary>
    private static string DescribeDisposeFailure(Type testClass, Exception exception)
        => TestCaseDiscovery.KindOf(testClass) switch
        {
            TestClassKind.NUnit => $"TearDown : {FrameworkOutcomes.Describe(exception, " : ")}",
            TestClassKind.Xunit => $"Test class {testClass.FullName} threw exception while it was disposed. {FrameworkOutcomes.Describe(exception, ": ")}",
            _ => $"Error calling Test Cleanup method for test class {testClass.FullName}: {FrameworkOutcomes.Describe(exception, ": ")}",
        };

    /// <summary>
    /// Runs a static lifecycle method such as <c>[AssemblyInitialize]</c> or <c>[ClassInitialize]</c>,
    /// handing an MSTest one the <c>TestContext</c> it takes. <paramref name="testClass"/> is the
    /// class the context describes.
    /// </summary>
    public static Task InvokeStaticAsync(MethodInfo method, Type testClass)
    {
        var parameters = method.GetParameters();
        var args = new object?[parameters.Length];
        if (parameters.Length > 0)
        {
            var contextType = parameters[0].ParameterType;
            if (MSTestContextFactory.IsTestContextType(contextType))
                args[0] = MSTestContextFactory.TryCreate(contextType, new TestCaseContext(testClass, testMethod: null));
        }

        return InvokeAsync(method, null, args);
    }

    /// <summary>
    /// Calls xUnit's <c>IAsyncLifetime.InitializeAsync</c> on <paramref name="instance"/>, a test class
    /// or a fixture, when it has one.
    /// </summary>
    internal static Task InitializeLifetimeAsync(object instance)
        => AsyncLifetimeOf(instance) is { } lifetime
            ? InvokeAsync(lifetime.GetMethod("InitializeAsync")!, instance, null)
            : Task.CompletedTask;

    /// <summary>
    /// Disposes <paramref name="instance"/>, a test class or a fixture, the way its framework does:
    /// xUnit's <c>IAsyncLifetime.DisposeAsync</c> and then <c>Dispose</c>, otherwise
    /// <c>DisposeAsync</c> or <c>Dispose</c>.
    /// </summary>
    internal static async Task DisposeInstanceAsync(object instance)
    {
        if (AsyncLifetimeOf(instance) is { } lifetime)
        {
            await InvokeAsync(lifetime.GetMethod("DisposeAsync")!, instance, null);
            (instance as IDisposable)?.Dispose();
        }
        else if (instance is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else if (instance is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    // xUnit 2's IAsyncLifetime, which is neither IDisposable nor IAsyncDisposable.
    private static Type? AsyncLifetimeOf(object instance)
        => instance.GetType().GetInterfaces().FirstOrDefault(i => i.FullName == "Xunit.IAsyncLifetime");

    /// <summary>
    /// The methods carrying <paramref name="attributeName"/> on <paramref name="testClass"/> and its
    /// base classes: base class first when <paramref name="baseFirst"/>, derived class first otherwise.
    /// With <paramref name="includeStatic"/>, static methods are among them, as NUnit's one-time
    /// setup and teardown can be either.
    /// </summary>
    internal static List<MethodInfo> GetInstanceHooks(Type testClass, string attributeName, bool baseFirst, bool includeStatic = false)
    {
        var flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        if (includeStatic)
            flags |= BindingFlags.Static;

        // GetMethods with FlattenHierarchy does not guarantee ordering, so walk the hierarchy.
        var levels = new List<IEnumerable<MethodInfo>>();
        for (var type = testClass; type is not null && type != typeof(object); type = type.BaseType)
        {
            levels.Add(type.GetMethods(flags)
                .Where(m => m.GetCustomAttributes(true).Any(a => a.GetType().Name == attributeName)));
        }

        if (baseFirst)
            levels.Reverse();

        return levels.SelectMany(level => level).ToList();
    }

    /// <summary>
    /// Fits a data row to <paramref name="method"/>'s parameters: fills omitted optional parameters
    /// with their defaults and gathers trailing values into a <c>params</c> array.
    /// </summary>
    internal static object?[]? BindArguments(MethodInfo method, object?[]? arguments)
    {
        var parameters = method.GetParameters();
        if (parameters.Length == 0)
            return arguments is { Length: > 0 } ? arguments : null;

        arguments ??= [];

        var last = parameters[^1];
        if (last.ParameterType.IsArray && last.IsDefined(typeof(ParamArrayAttribute)) && arguments.Length >= parameters.Length - 1)
        {
            var alreadyAnArray = arguments.Length == parameters.Length
                && (arguments[^1] is null || last.ParameterType.IsInstanceOfType(arguments[^1]));
            if (!alreadyAnArray)
            {
                var fixedCount = parameters.Length - 1;
                var rest = Array.CreateInstance(last.ParameterType.GetElementType()!, arguments.Length - fixedCount);
                for (var i = 0; i < rest.Length; i++)
                    rest.SetValue(arguments[fixedCount + i], i);
                arguments = [.. arguments.Take(fixedCount), rest];
            }
        }

        if (arguments.Length < parameters.Length && parameters.Skip(arguments.Length).All(p => p.IsOptional))
            arguments = [.. arguments, .. Enumerable.Repeat(Type.Missing, parameters.Length - arguments.Length)];

        if (arguments.Length != parameters.Length)
        {
            throw new InvalidOperationException(
                $"Test method {method.DeclaringType?.Name}.{method.Name} takes {parameters.Length} parameter(s) but was given "
                + $"{arguments.Length}. Supply them with [DataRow] or [DynamicData].");
        }

        return arguments;
    }

    private static Type? FindTestContextType(Type testClass)
    {
        foreach (var property in testClass.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.Name == "TestContext" && MSTestContextFactory.IsTestContextType(property.PropertyType))
                return property.PropertyType;
        }

        foreach (var constructor in testClass.GetConstructors())
        {
            var parameters = constructor.GetParameters();
            if (parameters.Length == 1 && MSTestContextFactory.IsTestContextType(parameters[0].ParameterType))
                return parameters[0].ParameterType;
        }

        return null;
    }

    private static object CreateInstance(Type testClass, object? context)
    {
        // MSTest 3.6 and later can take the TestContext as a constructor parameter instead.
        if (context is not null && testClass.GetConstructor(Type.EmptyTypes) is null)
        {
            var constructor = testClass.GetConstructors().FirstOrDefault(c =>
                c.GetParameters() is [var only] && only.ParameterType.IsInstanceOfType(context));
            if (constructor is not null)
                return constructor.Invoke([context]);
        }

        return Activator.CreateInstance(testClass)!;
    }

    private static void AssignTestContext(object instance, object context)
    {
        foreach (var property in instance.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.Name == "TestContext"
                && property.PropertyType.IsInstanceOfType(context)
                && property.GetSetMethod() is { } setter)
            {
                setter.Invoke(instance, [context]);
            }
        }
    }

    private static async Task RunInstanceHooksAsync(object instance, Type testClass, string attributeName, bool baseFirst)
    {
        foreach (var method in GetInstanceHooks(testClass, attributeName, baseFirst))
            await InvokeAsync(method, instance, null);
    }

    private static async Task RunCleanupHooksAsync(object instance, Type testClass, string attributeName, List<(Exception Exception, string Message)> failures)
    {
        foreach (var method in GetInstanceHooks(testClass, attributeName, baseFirst: false))
        {
            try
            {
                await InvokeAsync(method, instance, null);
            }
            catch (Exception ex)
            {
                var inner = Unwrap(ex);
                failures.Add((inner, DescribeCleanupFailure(method, attributeName, inner)));
            }
        }
    }

    internal static async Task InvokeAsync(MethodInfo method, object? instance, object?[]? args)
    {
        var result = method.Invoke(instance, args);
        if (result is Task task)
            await task;
    }

    internal static Exception Unwrap(Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner })
            ex = inner;
        return ex;
    }
}
