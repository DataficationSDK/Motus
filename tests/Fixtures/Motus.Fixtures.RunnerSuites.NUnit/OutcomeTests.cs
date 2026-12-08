using NUnit.Framework;

namespace Motus.Fixtures.RunnerSuites.NUnit.RunTimeOutcomes
{
    /// <summary>
    /// Tests that end themselves while they run: NUnit skips the first three and passes the last.
    /// [TearDown] records the outcome it reads from NUnit's TestContext.
    /// </summary>
    [TestFixture]
    public class RunTimeOutcomesFixture
    {
        [Test]
        public void Ignored() => Assert.Ignore("not on this platform");

        [Test]
        public void Inconclusive() => Assert.Inconclusive("could not tell");

        [Test]
        public void Assumed() => Assume.That(false, "precondition not met");

        [Test]
        public void PassesEarly() => Assert.Pass("done early");

        [TearDown]
        public void RecordOutcome()
            => Log.Write($"RunTimeOutcomesFixture {TestContext.CurrentContext.Test.Name} {TestContext.CurrentContext.Result.Outcome}");
    }
}

namespace Motus.Fixtures.RunnerSuites.NUnit.TearDownFailures
{
    /// <summary>A base class teardown, which still runs after the derived class's teardown throws.</summary>
    public abstract class ReleasingFixtureBase
    {
        [TearDown]
        public void Release() => Log.Write($"{GetType().Name} {TestContext.CurrentContext.Test.Name} released");
    }

    /// <summary>A [TearDown] that throws fails the test, whatever the test itself did, as under NUnit.</summary>
    [TestFixture]
    public class ThrowingTearDownFixture : ReleasingFixtureBase
    {
        [Test]
        public void Passes() { }

        [Test]
        public void Fails() => Assert.Fail("body failed on purpose");

        [Test]
        public void Ignored() => Assert.Ignore("not on this platform");

        [TearDown]
        public void Throws() => throw new InvalidOperationException("teardown failed on purpose");
    }

    /// <summary>NUnit disposes an instance per test as part of the test's teardown, and fails the test when that throws.</summary>
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class ThrowingDisposeFixture : IDisposable
    {
        [Test]
        public void Passes() { }

        public void Dispose() => throw new InvalidOperationException("dispose failed on purpose");
    }
}

namespace Motus.Fixtures.RunnerSuites.NUnit.SetupOutcomes
{
    /// <summary>A one-time setup that ignores the fixture skips each of its tests, as under NUnit.</summary>
    [TestFixture]
    public class IgnoringOneTimeSetUpFixture
    {
        [OneTimeSetUp]
        public void OneTimeSetUp() => Assert.Ignore("fixture does not apply");

        [Test]
        public void First() => Log.Write("IgnoringOneTimeSetUpFixture test ran");

        [Test]
        public void Second() => Log.Write("IgnoringOneTimeSetUpFixture test ran");
    }

    /// <summary>
    /// A fixture with an instance per test has a static one-time setup. When it throws, each test of
    /// the fixture fails with it and none of them runs.
    /// </summary>
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class FailingStaticOneTimeSetUpFixture
    {
        [OneTimeSetUp]
        public static void OneTimeSetUp()
        {
            Log.Write("FailingStaticOneTimeSetUpFixture one-time setup");
            throw new InvalidOperationException("one-time setup failed as intended");
        }

        [Test]
        public void First() => Log.Write("FailingStaticOneTimeSetUpFixture test ran");

        [Test]
        public void Second() => Log.Write("FailingStaticOneTimeSetUpFixture test ran");
    }
}
