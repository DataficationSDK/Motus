using NUnit.Framework;

namespace Motus.Fixtures.RunnerSuites.NUnit.Lifecycle
{
    /// <summary>One-time hooks on a base class, which run before and after the derived class's own.</summary>
    public abstract class FixtureBase
    {
        [OneTimeSetUp]
        public void BaseOneTimeSetUp() => Log.Write($"{GetType().Name} base one-time setup");

        [OneTimeTearDown]
        public void BaseOneTimeTearDown() => Log.Write($"{GetType().Name} base one-time teardown");
    }

    /// <summary>
    /// A fixture as NUnit runs it by default: one instance for all its tests, with instance and
    /// static one-time setup run on it before the first test.
    /// </summary>
    [TestFixture]
    public class SharedInstanceFixture : FixtureBase, IDisposable
    {
        private static int s_instances;

        private readonly int _instance = Interlocked.Increment(ref s_instances);
        private bool _oneTimeSetUp;

        [OneTimeSetUp]
        public static void StaticOneTimeSetUp() => Log.Write("SharedInstanceFixture static one-time setup");

        [OneTimeSetUp]
        public async Task OneTimeSetUpAsync()
        {
            await Task.Yield();
            _oneTimeSetUp = true;
            Log.Write("SharedInstanceFixture one-time setup");
        }

        [OneTimeTearDown]
        public void OneTimeTearDown() => Log.Write("SharedInstanceFixture one-time teardown");

        [SetUp]
        public void SetUp() => Log.Write("SharedInstanceFixture setup");

        public void Dispose() => Log.Write("SharedInstanceFixture disposed");

        [Test]
        public void First() => Check();

        [Test]
        public void Second() => Check();

        private void Check()
        {
            Assert.That(_oneTimeSetUp, "the instance one-time setup did not run on this instance");
            Log.Write($"SharedInstanceFixture test on instance {_instance}");
        }
    }

    /// <summary>A fixture without [TestFixture], which NUnit treats as optional.</summary>
    public class NoFixtureAttributeFixture : FixtureBase
    {
        [Test]
        public void Runs() => Log.Write("NoFixtureAttributeFixture test");
    }

    /// <summary>A fixture that asks for an instance per test; its one-time setup is static.</summary>
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class InstancePerTestCaseFixture
    {
        private static int s_instances;

        private readonly int _instance = Interlocked.Increment(ref s_instances);

        [OneTimeSetUp]
        public static void OneTimeSetUp() => Log.Write("InstancePerTestCaseFixture static one-time setup");

        [Test]
        public void First() => Log.Write($"InstancePerTestCaseFixture test on instance {_instance}");

        [Test]
        public void Second() => Log.Write($"InstancePerTestCaseFixture test on instance {_instance}");
    }
}

namespace Motus.Fixtures.RunnerSuites.NUnit.Failures
{
    /// <summary>A one-time setup that throws fails every test of the fixture; the teardown still runs.</summary>
    [TestFixture]
    public class FailingOneTimeSetUpFixture
    {
        [OneTimeSetUp]
        public void OneTimeSetUp() => throw new InvalidOperationException("one-time setup failed as intended");

        [OneTimeTearDown]
        public void OneTimeTearDown() => Log.Write("FailingOneTimeSetUpFixture one-time teardown");

        [Test]
        public void First() => Log.Write("FailingOneTimeSetUpFixture test ran");

        [Test]
        public void Second() => Log.Write("FailingOneTimeSetUpFixture test ran");
    }
}

namespace Motus.Fixtures.RunnerSuites.NUnit.Serial
{
    /// <summary>
    /// The tests of a fixture share its instance, so motus run never runs two of them at once, even
    /// when the fixture says its tests may run in parallel.
    /// </summary>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    public class NeverOverlapFixture
    {
        private int _running;

        [Test]
        public Task A() => RunAloneAsync();

        [Test]
        public Task B() => RunAloneAsync();

        [Test]
        public Task C() => RunAloneAsync();

        [Test]
        public Task D() => RunAloneAsync();

        private async Task RunAloneAsync()
        {
            var running = Interlocked.Increment(ref _running);
            try
            {
                Assert.That(running, Is.EqualTo(1), "another test of this fixture was running");
                await Task.Delay(100);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}

namespace Motus.Fixtures.RunnerSuites.NUnit.Outcome
{
    /// <summary>
    /// [TearDown] reads the test's outcome from NUnit's TestContext, as MotusTestBase does to keep or
    /// discard a failure trace, and [SetUp] and [TearDown] see the same test id, which a base class
    /// can key what it creates for the test by. Two fixtures, so that tests running at the same
    /// time on separate workers each read their own.
    /// </summary>
    public abstract class OutcomeFixtureBase
    {
        [SetUp]
        public void RecordId() => Log.Write($"{GetType().Name} {TestContext.CurrentContext.Test.Name} id {TestContext.CurrentContext.Test.ID}");

        [Test]
        public async Task FailsAnAssertion()
        {
            await Task.Delay(50);
            Assert.Fail("failed on purpose");
        }

        [Test]
        public async Task Passes() => await Task.Delay(50);

        [Test]
        public async Task Throws()
        {
            await Task.Delay(50);
            throw new InvalidOperationException("threw on purpose");
        }

        [Test]
        public async Task PassesAfterAFailure() => await Task.Delay(50);

        [TearDown]
        public void RecordOutcome()
        {
            Log.Write($"{GetType().Name} {TestContext.CurrentContext.Test.Name} id {TestContext.CurrentContext.Test.ID}");
            Log.Write($"{GetType().Name} {TestContext.CurrentContext.Test.Name} {TestContext.CurrentContext.Result.Outcome.Status}");
        }
    }

    [TestFixture]
    public class OutcomeFixtureA : OutcomeFixtureBase;

    [TestFixture]
    public class OutcomeFixtureB : OutcomeFixtureBase;
}
