using System.Collections.Concurrent;
using System.Reflection;

namespace Motus.Runner.Services.Execution;

/// <summary>
/// NUnit's own <c>TestContext.CurrentContext</c> for one test run outside NUnit's engine, so that
/// what a test and its <c>[SetUp]</c> and <c>[TearDown]</c> read from it describes that test: its
/// name and method, and in teardown its outcome, which <c>MotusTestBase</c> keeps or discards the
/// failure trace by. Outside the engine NUnit hands back a stand-in test whose outcome is always
/// inconclusive. Built by reflection from the NUnit the test assembly references, so the runner
/// needs no reference to NUnit.
/// </summary>
/// <remarks>
/// The context is NUnit's <c>TestExecutionContext.IsolatedContext</c>, which NUnit keeps in an
/// <c>AsyncLocal</c>, so each test sees its own, including tests running at the same time on other
/// workers. Disposing it puts back the context that was current before.
/// </remarks>
internal sealed class NUnitTestContext : IDisposable
{
    private static readonly ConcurrentDictionary<Assembly, NUnitTypes?> s_types = new();

    private readonly NUnitTypes _types;
    private readonly IDisposable _isolated;
    private readonly object? _result;

    private NUnitTestContext(NUnitTypes types, IDisposable isolated, object? result)
    {
        _types = types;
        _isolated = isolated;
        _result = result;
    }

    /// <summary>
    /// Enters a context for <paramref name="testMethod"/> of <paramref name="testClass"/>, or returns
    /// null when the test assembly does not reference NUnit or its NUnit lacks what this needs.
    /// </summary>
    public static NUnitTestContext? TryEnter(Type testClass, MethodInfo testMethod)
    {
        var types = s_types.GetOrAdd(testClass.Assembly, NUnitTypes.Find);
        if (types is null)
            return null;

        IDisposable? isolated = null;
        try
        {
            isolated = (IDisposable)Activator.CreateInstance(types.IsolatedContext)!;
            var context = types.CurrentContext.GetValue(null)!;

            var test = types.TestMethodConstructor.Invoke([types.MethodWrapperConstructor.Invoke([testClass, testMethod])]);
            types.CurrentTest.SetValue(context, test);
            var result = types.MakeTestResult.Invoke(test, null);
            types.CurrentResult.SetValue(context, result);

            return new NUnitTestContext(types, isolated, result);
        }
        catch (Exception)
        {
            // The test still runs, with the context NUnit gives a test outside its engine.
            isolated?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Records how the test ended, before its teardown runs: passed when <paramref name="failure"/>
    /// is null, otherwise as NUnit records that exception (an assertion as a failure, anything else
    /// as an error, both of which read as failed).
    /// </summary>
    public void SetOutcome(Exception? failure)
    {
        if (_result is null)
            return;

        try
        {
            if (failure is null)
                _types.SetResult.Invoke(_result, [_types.Success]);
            else
                _types.RecordException.Invoke(_result, [failure]);
        }
        catch (Exception)
        {
            // Teardown then reads the outcome as NUnit left it.
        }
    }

    public void Dispose() => _isolated.Dispose();

    private sealed record NUnitTypes(
        Type IsolatedContext,
        PropertyInfo CurrentContext,
        PropertyInfo CurrentTest,
        PropertyInfo CurrentResult,
        ConstructorInfo MethodWrapperConstructor,
        ConstructorInfo TestMethodConstructor,
        MethodInfo MakeTestResult,
        MethodInfo SetResult,
        MethodInfo RecordException,
        object Success)
    {
        public static NUnitTypes? Find(Assembly testAssembly)
        {
            try
            {
                var reference = testAssembly.GetReferencedAssemblies().FirstOrDefault(a => a.Name == "nunit.framework");
                if (reference is null)
                    return null;

                var nunit = Assembly.Load(reference);
                var contextType = nunit.GetType("NUnit.Framework.Internal.TestExecutionContext");
                var isolatedType = nunit.GetType("NUnit.Framework.Internal.TestExecutionContext+IsolatedContext");
                var methodWrapperType = nunit.GetType("NUnit.Framework.Internal.MethodWrapper");
                var testMethodType = nunit.GetType("NUnit.Framework.Internal.TestMethod");
                var resultType = nunit.GetType("NUnit.Framework.Internal.TestResult");
                var resultStateType = nunit.GetType("NUnit.Framework.Interfaces.ResultState");
                var methodInfoInterface = nunit.GetType("NUnit.Framework.Interfaces.IMethodInfo");
                if (contextType is null || isolatedType is null || methodWrapperType is null || testMethodType is null
                    || resultType is null || resultStateType is null || methodInfoInterface is null
                    || !typeof(IDisposable).IsAssignableFrom(isolatedType))
                {
                    return null;
                }

                var success = resultStateType.GetField("Success", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                    ?? resultStateType.GetProperty("Success", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);

                var parts = (
                    CurrentContext: contextType.GetProperty("CurrentContext", BindingFlags.Public | BindingFlags.Static),
                    CurrentTest: contextType.GetProperty("CurrentTest", BindingFlags.Public | BindingFlags.Instance),
                    CurrentResult: contextType.GetProperty("CurrentResult", BindingFlags.Public | BindingFlags.Instance),
                    MethodWrapper: methodWrapperType.GetConstructor([typeof(Type), typeof(MethodInfo)]),
                    TestMethod: testMethodType.GetConstructor([methodInfoInterface]),
                    MakeTestResult: testMethodType.GetMethod("MakeTestResult", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes),
                    SetResult: resultType.GetMethod("SetResult", BindingFlags.Public | BindingFlags.Instance, [resultStateType]),
                    RecordException: resultType.GetMethod("RecordException", BindingFlags.Public | BindingFlags.Instance, [typeof(Exception)]));

                if (parts.CurrentContext is null || parts.CurrentTest?.SetMethod is not { IsPublic: true }
                    || parts.CurrentResult?.SetMethod is not { IsPublic: true } || parts.MethodWrapper is null
                    || parts.TestMethod is null || parts.MakeTestResult is null || parts.SetResult is null
                    || parts.RecordException is null || success is null)
                {
                    return null;
                }

                return new NUnitTypes(isolatedType, parts.CurrentContext, parts.CurrentTest, parts.CurrentResult, parts.MethodWrapper,
                    parts.TestMethod, parts.MakeTestResult, parts.SetResult, parts.RecordException, success);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
