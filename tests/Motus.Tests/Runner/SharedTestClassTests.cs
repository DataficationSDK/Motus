using Motus.Runner.Services.Execution;

namespace Motus.Tests.Runner;

/// <summary>
/// An NUnit fixture's tests share one instance, set up once before the first of them and torn
/// down after the last. The host tears it down after the last test the run said it would ask for,
/// and when the run said nothing, at cleanup, as it always did.
/// </summary>
[TestClass]
public class SharedTestClassTests
{
    #region Fixtures (found by the runners through attributes named as NUnit's, which MSTest ignores)

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class TestFixtureAttribute : Attribute;

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestAttribute : Attribute;

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class OneTimeSetUpAttribute : Attribute;

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class OneTimeTearDownAttribute : Attribute;

    [TestFixture]
    public class SharedFixtureForPlanTests
    {
        public static List<string> Log { get; } = [];

        private static int s_instances;
        private readonly int _instance = Interlocked.Increment(ref s_instances);

        [OneTimeSetUp]
        public void OneTimeSetUp() => Log.Add($"one-time setup {_instance}");

        [OneTimeTearDown]
        public void OneTimeTearDown() => Log.Add($"one-time teardown {_instance}");

        [Test]
        public void First() => Log.Add($"test {_instance}");

        [Test]
        public void Second() => Log.Add($"test {_instance}");
    }

    #endregion

    [TestMethod]
    public async Task WithAPlan_TheFixtureIsTornDownAfterItsLastTest()
    {
        var (host, cases) = CreateHost();
        await host.InitializeAsync(cases.Select(c => c.Id).ToList());

        foreach (var testCase in cases)
            Assert.IsTrue((await host.RunAsync(testCase)).Passed);

        var instance = InstanceOfFirstTest();
        CollectionAssert.AreEqual(
            new[] { $"one-time setup {instance}", $"test {instance}", $"test {instance}", $"one-time teardown {instance}" },
            SharedFixtureForPlanTests.Log,
            "both tests run on the instance set up for them, and it is torn down after the second");

        await host.CleanupAsync();
        Assert.AreEqual(4, SharedFixtureForPlanTests.Log.Count, "cleanup has nothing left to tear down");
    }

    [TestMethod]
    public async Task WithoutAPlan_TheFixtureIsTornDownAtCleanup()
    {
        var (host, cases) = CreateHost();
        await host.InitializeAsync();

        foreach (var testCase in cases)
            Assert.IsTrue((await host.RunAsync(testCase)).Passed);

        var instance = InstanceOfFirstTest();
        CollectionAssert.AreEqual(
            new[] { $"one-time setup {instance}", $"test {instance}", $"test {instance}" },
            SharedFixtureForPlanTests.Log);

        await host.CleanupAsync();
        Assert.AreEqual($"one-time teardown {instance}", SharedFixtureForPlanTests.Log[^1]);
    }

    /// <summary>
    /// A retry of the last planned test sets the fixture up again, and has to tear it down again
    /// when it finishes: left until cleanup, it would hold its browser for the rest of the run.
    /// </summary>
    [TestMethod]
    public async Task ATestAskedForAfterTheTearDown_SetsTheFixtureUpAndTearsItDownAgain()
    {
        var (host, cases) = CreateHost();
        await host.InitializeAsync(cases.Select(c => c.Id).ToList());

        foreach (var testCase in cases)
            await host.RunAsync(testCase);
        var retry = await host.RunAsync(cases[^1]);

        Assert.IsTrue(retry.Passed);
        Assert.AreEqual(2, SharedFixtureForPlanTests.Log.Count(l => l.StartsWith("one-time setup", StringComparison.Ordinal)));
        Assert.AreEqual(2, SharedFixtureForPlanTests.Log.Count(l => l.StartsWith("one-time teardown", StringComparison.Ordinal)),
            "the retry's fixture is torn down when the retry finishes, before cleanup: " + string.Join(" | ", SharedFixtureForPlanTests.Log));
        StringAssert.StartsWith(SharedFixtureForPlanTests.Log[^1], "one-time teardown");

        await host.CleanupAsync();
        Assert.AreEqual(2, SharedFixtureForPlanTests.Log.Count(l => l.StartsWith("one-time teardown", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task WithoutAPlan_ARepeatedTestDoesNotTearTheFixtureDownBeforeCleanup()
    {
        var (host, cases) = CreateHost();
        await host.InitializeAsync();

        foreach (var testCase in cases)
            await host.RunAsync(testCase);
        await host.RunAsync(cases[^1]);

        Assert.AreEqual(1, SharedFixtureForPlanTests.Log.Count(l => l.StartsWith("one-time setup", StringComparison.Ordinal)));
        Assert.IsFalse(SharedFixtureForPlanTests.Log.Any(l => l.StartsWith("one-time teardown", StringComparison.Ordinal)));
    }

    private static (InProcessTestHost Host, List<DiscoveredTestCase> Cases) CreateHost()
    {
        SharedFixtureForPlanTests.Log.Clear();
        var assembly = typeof(SharedFixtureForPlanTests).Assembly;
        var cases = TestCaseDiscovery.Discover(assembly, nameof(SharedFixtureForPlanTests)).OrderBy(c => c.FullName, StringComparer.Ordinal).ToList();
        Assert.AreEqual(2, cases.Count, string.Join(" | ", cases.Select(c => c.FullName)));
        return (new InProcessTestHost(assembly, cases), cases);
    }

    private static string InstanceOfFirstTest() => SharedFixtureForPlanTests.Log[0]["one-time setup ".Length..];
}
