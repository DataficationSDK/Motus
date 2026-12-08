using System.Reflection;

namespace Motus.Runner.Services.Execution;

/// <summary>
/// The test classes of one assembly whose tests share state, each run the way its framework runs
/// it: an NUnit fixture's tests on one instance between its one-time setup and teardown, and an
/// xUnit class's tests each on a new instance built with the class's fixtures and its collection's.
/// MSTest classes, and NUnit fixtures that ask for an instance per test, have none.
/// </summary>
/// <remarks>
/// What a class's tests share is torn down after the last of them that the run said it would ask
/// for (<see cref="Plan"/>), and otherwise when the host cleans up. A test asked for after that, such
/// as a retry, sets it up again and tears it down again when it finishes.
/// </remarks>
internal sealed class SharedTestClasses(Assembly assembly, Action<string> log)
{
    private readonly Dictionary<Type, SharedTestClass?> _classes = [];
    private readonly Dictionary<string, XunitCollection> _collections = new(StringComparer.Ordinal);
    private Dictionary<string, Type>? _collectionDefinitions;

    /// <summary>The shared state of <paramref name="testClass"/>, or null when its tests share none.</summary>
    public SharedTestClass? For(Type testClass)
    {
        lock (_classes)
        {
            if (!_classes.TryGetValue(testClass, out var shared))
            {
                shared = TestCaseDiscovery.KindOf(testClass) switch
                {
                    TestClassKind.NUnit when !HasInstancePerTestCase(testClass) => new NUnitSharedFixture(testClass, log),
                    TestClassKind.Xunit => new XunitTestClass(testClass, CollectionOf(testClass), log),
                    _ => null,
                };
                _classes[testClass] = shared;
            }

            return shared;
        }
    }

    /// <summary>Notes the test cases the run will ask for, so that each class is torn down after its last.</summary>
    public void Plan(IEnumerable<DiscoveredTestCase> cases)
    {
        foreach (var testCase in cases)
        {
            var shared = For(testCase.TestClass);
            if (shared is null)
                continue;

            shared.AddPlanned(testCase.Id);
            if (shared is XunitTestClass xunit)
                xunit.Collection.AddPlannedClass(xunit);
        }
    }

    /// <summary>
    /// Called after each test of <paramref name="shared"/>, while its gate is held. Tears the class
    /// down after the last test the run planned for it, and after any test that runs once those are
    /// done, such as a retry; its xUnit collection likewise after the last class.
    /// </summary>
    public async Task CompleteAsync(SharedTestClass shared, DiscoveredTestCase testCase)
    {
        if (!shared.CompletePlanned(testCase.Id))
            return;

        await shared.TearDownAsync();
        if (shared is XunitTestClass xunit && xunit.Collection.CompleteClass(xunit))
            await xunit.Collection.DisposeAsync();
    }

    /// <summary>Tears down every class and collection still set up.</summary>
    public async Task CleanupAsync()
    {
        List<SharedTestClass> classes;
        List<XunitCollection> collections;
        lock (_classes)
        {
            classes = _classes.Values.OfType<SharedTestClass>().ToList();
            collections = _collections.Values.ToList();
        }

        foreach (var shared in classes)
            await shared.TearDownAsync();
        foreach (var collection in collections)
            await collection.DisposeAsync();
    }

    // NUnit's [FixtureLifeCycle(LifeCycle.InstancePerTestCase)], on the class or the assembly.
    private bool HasInstancePerTestCase(Type testClass)
    {
        static bool IsPerTestCase(object attribute)
            => attribute.GetType().Name == "FixtureLifeCycleAttribute"
               && attribute.GetType().GetProperty("LifeCycle")?.GetValue(attribute)?.ToString() == "InstancePerTestCase";

        return testClass.GetCustomAttributes(true).Any(IsPerTestCase)
            || assembly.GetCustomAttributes(true).Any(IsPerTestCase);
    }

    private XunitCollection CollectionOf(Type testClass)
    {
        // A class without [Collection] is a collection of its own, as under xUnit.
        var name = XunitNameOf(testClass, "CollectionAttribute", inherit: true);
        var key = name is null ? $"class:{testClass.FullName}" : $"collection:{name}";
        if (!_collections.TryGetValue(key, out var collection))
        {
            // xUnit reads collection definitions only from the test assembly, so a [Collection] that
            // names one declared elsewhere, such as MotusCollection, is an ordinary collection.
            _collectionDefinitions ??= assembly.GetExportedTypes()
                .Select(t => (Type: t, Name: XunitNameOf(t, "CollectionDefinitionAttribute", inherit: false)))
                .Where(d => d.Name is not null)
                .GroupBy(d => d.Name!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Type, StringComparer.Ordinal);

            var definition = name is not null && _collectionDefinitions.TryGetValue(name, out var found) ? found : null;
            collection = new XunitCollection(definition, log);
            _collections[key] = collection;
        }

        return collection;
    }

    /// <summary>
    /// The name given to xUnit's <c>[Collection]</c> or <c>[CollectionDefinition]</c>. xUnit 2 keeps
    /// it only in the attribute's constructor arguments, so it is read from the metadata.
    /// </summary>
    private static string? XunitNameOf(Type type, string attributeName, bool inherit)
    {
        for (var current = type; current is not null && current != typeof(object); current = inherit ? current.BaseType : null)
        {
            var name = current.GetCustomAttributesData()
                .Where(a => a.AttributeType.Name == attributeName && a.ConstructorArguments.Count == 1)
                .Select(a => a.ConstructorArguments[0].Value as string)
                .FirstOrDefault(n => n is not null);
            if (name is not null)
                return name;
        }

        return null;
    }
}

/// <summary>
/// What the tests of one class share, and the gate they hold one at a time while they run, since a
/// shared instance or a fixture's page cannot serve two tests at once.
/// </summary>
internal abstract class SharedTestClass(Type testClass, SemaphoreSlim gate)
{
    private readonly HashSet<string> _planned = new(StringComparer.Ordinal);
    private bool _hasPlan;

    public Type TestClass { get; } = testClass;

    /// <summary>Held while one of the tests that share this state runs.</summary>
    public SemaphoreSlim Gate { get; } = gate;

    /// <summary>False when the instance a test runs on outlives the test.</summary>
    public abstract bool DisposesInstance { get; }

    /// <summary>Sets up what the tests share if it is not, then returns the instance for the next test.</summary>
    /// <exception cref="TestClassSetupException">The shared setup failed, now or for an earlier test.</exception>
    public abstract Task<object> CreateInstanceAsync();

    /// <summary>Tears down what the tests share. Failures are logged, not thrown.</summary>
    public abstract Task TearDownAsync();

    public void AddPlanned(string testId)
    {
        lock (_planned)
        {
            _planned.Add(testId);
            _hasPlan = true;
        }
    }

    /// <summary>
    /// True when the run planned tests for this class and none of them is left once
    /// <paramref name="testId"/> is done. That holds for every test after the last planned one,
    /// such as a retry, so whatever it set up again is torn down again.
    /// </summary>
    public bool CompletePlanned(string testId)
    {
        lock (_planned)
        {
            _planned.Remove(testId);
            return _hasPlan && _planned.Count == 0;
        }
    }
}

/// <summary>
/// An NUnit fixture as NUnit runs it by default: one instance for all its tests, its
/// <c>[OneTimeSetUp]</c> methods, static or not, base class first before the first test, and its
/// <c>[OneTimeTearDown]</c> methods derived class first, then <c>Dispose</c>, after the last.
/// </summary>
internal sealed class NUnitSharedFixture(Type testClass, Action<string> log) : SharedTestClass(testClass, new SemaphoreSlim(1, 1))
{
    private bool _setUp;
    private object? _instance;
    private TestClassSetupException? _failure;

    public override bool DisposesInstance => false;

    public override async Task<object> CreateInstanceAsync()
    {
        if (!_setUp)
        {
            _setUp = true;
            try
            {
                _instance = Activator.CreateInstance(TestClass)!;
            }
            catch (Exception ex)
            {
                var inner = TestCaseInvoker.Unwrap(ex);
                _failure = new TestClassSetupException($"{TestClass.Name} could not be created: {inner.Message}", inner);
            }

            try
            {
                if (_instance is not null)
                {
                    foreach (var hook in TestCaseInvoker.GetInstanceHooks(TestClass, "OneTimeSetUpAttribute", baseFirst: true, includeStatic: true))
                        await TestCaseInvoker.InvokeAsync(hook, hook.IsStatic ? null : _instance, null);
                }
            }
            catch (Exception ex)
            {
                // NUnit fails, or skips, every test of the fixture with it.
                _failure = TestClassSetupException.ForOneTimeSetUp(TestCaseInvoker.Unwrap(ex));
            }
        }

        if (_failure is not null)
            throw _failure;
        return _instance!;
    }

    public override async Task TearDownAsync()
    {
        var instance = _instance;
        _setUp = false;
        _instance = null;
        _failure = null;

        // A fixture that could not be created has nothing to tear down. One whose setup failed
        // still gets its teardown, as under NUnit.
        if (instance is null)
            return;

        foreach (var hook in TestCaseInvoker.GetInstanceHooks(TestClass, "OneTimeTearDownAttribute", baseFirst: false, includeStatic: true))
        {
            try
            {
                await TestCaseInvoker.InvokeAsync(hook, hook.IsStatic ? null : instance, null);
            }
            catch (Exception ex)
            {
                log($"OneTimeTearDown failed for {TestClass.FullName}: {TestCaseInvoker.Unwrap(ex).Message}");
            }
        }

        try
        {
            await TestCaseInvoker.DisposeInstanceAsync(instance);
        }
        catch (Exception ex)
        {
            log($"Dispose failed for {TestClass.FullName}: {TestCaseInvoker.Unwrap(ex).Message}");
        }
    }
}

/// <summary>
/// An xUnit 2 test class: a new instance for each test, built through its only public constructor
/// from its class fixtures (<c>IClassFixture&lt;T&gt;</c>), its collection's fixtures and an
/// <c>ITestOutputHelper</c>. Its tests share the gate of its collection, whose tests xUnit runs one
/// after another.
/// </summary>
internal sealed class XunitTestClass(Type testClass, XunitCollection collection, Action<string> log)
    : SharedTestClass(testClass, collection.Gate)
{
    private List<(Type Type, object Fixture)>? _fixtures;
    private TestClassSetupException? _failure;

    public XunitCollection Collection { get; } = collection;

    public override bool DisposesInstance => true;

    public override async Task<object> CreateInstanceAsync()
    {
        var collectionFixtures = await Collection.GetFixturesAsync();

        if (_fixtures is null)
        {
            _fixtures = [];
            foreach (var fixtureType in XunitFixtures.Declared(TestClass, "Xunit.IClassFixture`1"))
            {
                try
                {
                    _fixtures.Add((fixtureType, await XunitFixtures.CreateAsync(fixtureType, "Class fixture", collectionFixtures)));
                }
                catch (TestClassSetupException ex)
                {
                    // xUnit fails every test of the class with it.
                    _failure = ex;
                    break;
                }
            }
        }

        if (_failure is not null)
            throw _failure;

        var constructors = TestClass.GetConstructors();
        if (constructors.Length != 1)
        {
            throw new InvalidOperationException(
                $"{TestClass.Name} has {constructors.Length} public constructors. A test class is built through its only public constructor, as under xUnit.");
        }

        var parameters = constructors[0].GetParameters();
        var arguments = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var type = parameters[i].ParameterType;
            arguments[i] = _fixtures.FirstOrDefault(f => f.Type == type).Fixture
                ?? (collectionFixtures.TryGetValue(type, out var shared) ? shared : null)
                ?? (type.FullName == "Xunit.Abstractions.ITestOutputHelper" ? ConsoleTestOutput.Create(type) : null)
                ?? throw new InvalidOperationException(
                    $"{TestClass.Name} cannot be created: its constructor parameter '{parameters[i].Name}' ({type.Name}) is not a class fixture, "
                    + "a collection fixture or ITestOutputHelper, which are what motus run supplies to an xUnit test class.");
        }

        return constructors[0].Invoke(arguments);
    }

    public override async Task TearDownAsync()
    {
        var fixtures = _fixtures;
        _fixtures = null;
        _failure = null;
        if (fixtures is not null)
            await XunitFixtures.DisposeAsync(fixtures, "Class fixture", log);
    }
}

/// <summary>
/// An xUnit 2 test collection: the fixtures its <c>[CollectionDefinition]</c> declares with
/// <c>ICollectionFixture&lt;T&gt;</c>, created for its first test and disposed after its last class,
/// and the gate its tests run one at a time behind.
/// </summary>
internal sealed class XunitCollection(Type? definition, Action<string> log)
{
    private readonly HashSet<XunitTestClass> _plannedClasses = [];
    private bool _hasPlan;
    private readonly SemaphoreSlim _fixturesLock = new(1, 1);
    private List<(Type Type, object Fixture)>? _fixtures;
    private TestClassSetupException? _failure;

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public async Task<IReadOnlyDictionary<Type, object>> GetFixturesAsync()
    {
        await _fixturesLock.WaitAsync();
        try
        {
            if (_fixtures is null)
            {
                _fixtures = [];
                foreach (var fixtureType in definition is null ? [] : XunitFixtures.Declared(definition, "Xunit.ICollectionFixture`1"))
                {
                    try
                    {
                        _fixtures.Add((fixtureType, await XunitFixtures.CreateAsync(fixtureType, "Collection fixture", new Dictionary<Type, object>())));
                    }
                    catch (TestClassSetupException ex)
                    {
                        _failure = ex;
                        break;
                    }
                }
            }

            if (_failure is not null)
                throw _failure;
            return _fixtures.ToDictionary(f => f.Type, f => f.Fixture);
        }
        finally
        {
            _fixturesLock.Release();
        }
    }

    public void AddPlannedClass(XunitTestClass testClass)
    {
        lock (_plannedClasses)
        {
            _plannedClasses.Add(testClass);
            _hasPlan = true;
        }
    }

    /// <summary>
    /// True when the run planned classes for this collection and none of them is left once
    /// <paramref name="testClass"/> is done, including for a class finishing again after a retry.
    /// </summary>
    public bool CompleteClass(XunitTestClass testClass)
    {
        lock (_plannedClasses)
        {
            _plannedClasses.Remove(testClass);
            return _hasPlan && _plannedClasses.Count == 0;
        }
    }

    public async Task DisposeAsync()
    {
        List<(Type Type, object Fixture)>? fixtures;
        await _fixturesLock.WaitAsync();
        try
        {
            fixtures = _fixtures;
            _fixtures = null;
            _failure = null;
        }
        finally
        {
            _fixturesLock.Release();
        }

        if (fixtures is not null)
            await XunitFixtures.DisposeAsync(fixtures, "Collection fixture", log);
    }
}

/// <summary>Creates and disposes xUnit fixtures by reflection.</summary>
internal static class XunitFixtures
{
    /// <summary>The fixture types <paramref name="type"/> declares through the generic interface <paramref name="interfaceName"/>.</summary>
    public static IEnumerable<Type> Declared(Type type, string interfaceName)
        => type.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition().FullName == interfaceName)
            .Select(i => i.GetGenericArguments()[0]);

    /// <summary>
    /// Builds a fixture through its only public constructor, whose parameters come from
    /// <paramref name="available"/>, then runs its <c>IAsyncLifetime.InitializeAsync</c>.
    /// </summary>
    /// <exception cref="TestClassSetupException">The fixture could not be built or initialized.</exception>
    public static async Task<object> CreateAsync(Type fixtureType, string role, IReadOnlyDictionary<Type, object> available)
    {
        try
        {
            var constructors = fixtureType.GetConstructors();
            if (constructors.Length != 1)
                throw new InvalidOperationException($"it has {constructors.Length} public constructors, and a fixture is built through its only public constructor");

            var arguments = constructors[0].GetParameters()
                .Select(p => available.TryGetValue(p.ParameterType, out var value)
                    ? value
                    : throw new InvalidOperationException(
                        $"its constructor parameter '{p.Name}' ({p.ParameterType.Name}) is not a collection fixture of the test class's collection"))
                .ToArray();

            var fixture = constructors[0].Invoke(arguments);
            await TestCaseInvoker.InitializeLifetimeAsync(fixture);
            return fixture;
        }
        catch (Exception ex)
        {
            var inner = TestCaseInvoker.Unwrap(ex);
            throw new TestClassSetupException($"{role} {fixtureType.Name} failed: {inner.Message}", inner);
        }
    }

    /// <summary>Disposes fixtures in the reverse of the order they were created in, logging failures.</summary>
    public static async Task DisposeAsync(List<(Type Type, object Fixture)> fixtures, string role, Action<string> log)
    {
        for (var i = fixtures.Count - 1; i >= 0; i--)
        {
            try
            {
                await TestCaseInvoker.DisposeInstanceAsync(fixtures[i].Fixture);
            }
            catch (Exception ex)
            {
                log($"{role} {fixtures[i].Type.Name} failed to dispose: {TestCaseInvoker.Unwrap(ex).Message}");
            }
        }
    }
}

/// <summary>
/// An xUnit <c>ITestOutputHelper</c> that writes to the console, where <c>motus run</c> shows what
/// tests print.
/// </summary>
internal class ConsoleTestOutput : DispatchProxy
{
    public static object Create(Type helperType) => DispatchProxy.Create(helperType, typeof(ConsoleTestOutput));

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod?.Name, args)
        {
            case ("WriteLine", [string message]):
                Console.WriteLine(message);
                break;
            case ("WriteLine", [string format, object?[] values]):
                Console.WriteLine(format, values);
                break;
        }

        return null;
    }
}

/// <summary>
/// The failure of setup that a class's tests share, which fails each of them. Carries the stack
/// trace of the original failure, since it is thrown again for every test.
/// </summary>
internal sealed class TestClassSetupException(string message, Exception inner) : Exception(message, inner)
{
    public override string? StackTrace => InnerException?.StackTrace;

    /// <summary>
    /// An NUnit <c>[OneTimeSetUp]</c> that threw, which fails each test of the fixture, or that
    /// called <c>Assert.Ignore</c> or <c>Assert.Inconclusive</c>, which skips each one, worded as
    /// NUnit words a skip.
    /// </summary>
    public static TestClassSetupException ForOneTimeSetUp(Exception inner)
        => new(FrameworkOutcomes.IsSkip(inner) ? $"OneTimeSetUp: {inner.Message}" : $"OneTimeSetUp failed: {inner.Message}", inner);
}
