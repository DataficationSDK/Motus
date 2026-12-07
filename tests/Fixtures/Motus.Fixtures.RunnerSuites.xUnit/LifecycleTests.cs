using Xunit;
using Xunit.Abstractions;

namespace Motus.Fixtures.RunnerSuites.xUnit.Lifecycle
{
    /// <summary>A class fixture with setup and teardown of its own, shared by the tests of one class.</summary>
    public sealed class ClassFixture : IAsyncLifetime, IDisposable
    {
        public bool Initialized { get; private set; }

        public Task InitializeAsync()
        {
            Initialized = true;
            Log.Write("ClassFixtureTests fixture initialized");
            return Task.CompletedTask;
        }

        public Task DisposeAsync()
        {
            Log.Write("ClassFixtureTests fixture disposed async");
            return Task.CompletedTask;
        }

        public void Dispose() => Log.Write("ClassFixtureTests fixture disposed");
    }

    /// <summary>
    /// The class the docs show: a class fixture taken in the constructor, plus the test class's own
    /// IAsyncLifetime and IDisposable, and an ITestOutputHelper.
    /// </summary>
    public class ClassFixtureTests : IClassFixture<ClassFixture>, IAsyncLifetime, IDisposable
    {
        private static int s_instances;

        private readonly ClassFixture _fixture;
        private readonly int _instance = Interlocked.Increment(ref s_instances);
        private bool _initialized;

        public ClassFixtureTests(ClassFixture fixture, ITestOutputHelper output)
        {
            _fixture = fixture;
            output.WriteLine("written through ITestOutputHelper by instance {0}", _instance);
            Log.Write($"ClassFixtureTests constructed {_instance}");
        }

        public Task InitializeAsync()
        {
            _initialized = true;
            Log.Write($"ClassFixtureTests initialized {_instance}");
            return Task.CompletedTask;
        }

        public Task DisposeAsync()
        {
            Log.Write($"ClassFixtureTests disposed async {_instance}");
            return Task.CompletedTask;
        }

        public void Dispose() => Log.Write($"ClassFixtureTests disposed {_instance}");

        [Fact]
        public void First() => Check();

        [Fact]
        public void Second() => Check();

        [Fact(Skip = "skipped on purpose")]
        public void Skipped() => throw new InvalidOperationException("a skipped test ran");

        private void Check()
        {
            Assert.True(_initialized, "the test class's InitializeAsync did not run");
            Assert.True(_fixture.Initialized, "the class fixture's InitializeAsync did not run");
            Log.Write($"ClassFixtureTests test on instance {_instance}");
        }
    }

    [CollectionDefinition(Name)]
    public class SharedResourceCollection : ICollectionFixture<SharedResource>
    {
        public const string Name = "Shared resource";
    }

    /// <summary>A collection fixture, shared by every class in its collection.</summary>
    public sealed class SharedResource : IAsyncLifetime
    {
        public bool Initialized { get; private set; }

        public Task InitializeAsync()
        {
            Initialized = true;
            Log.Write("CollectionTests shared resource initialized");
            return Task.CompletedTask;
        }

        public Task DisposeAsync()
        {
            Log.Write("CollectionTests shared resource disposed");
            return Task.CompletedTask;
        }
    }

    /// <summary>A class fixture that takes the collection fixture, as BrowserContextFixture&lt;T&gt; does.</summary>
    public sealed class PerClassResource(SharedResource shared)
    {
        public SharedResource Shared { get; } = shared;
    }

    public abstract class CollectionTestsBase(SharedResource shared, PerClassResource perClass)
    {
        [Fact]
        public void SeesTheCollectionFixture()
        {
            Assert.True(shared.Initialized, "the collection fixture's InitializeAsync did not run");
            Assert.Same(shared, perClass.Shared);
            Log.Write($"CollectionTests test in {GetType().Name}");
        }
    }

    [Collection(SharedResourceCollection.Name)]
    public class CollectionTestsA(SharedResource shared, PerClassResource perClass)
        : CollectionTestsBase(shared, perClass), IClassFixture<PerClassResource>;

    [Collection(SharedResourceCollection.Name)]
    public class CollectionTestsB(SharedResource shared, PerClassResource perClass)
        : CollectionTestsBase(shared, perClass), IClassFixture<PerClassResource>;

    /// <summary>Only a theory, which motus run does not run, so not a test class to it.</summary>
    public class TheoryOnlyTests
    {
        [Theory]
        [InlineData(1)]
        public void IsNotRun(int value) => Assert.Equal(1, value);
    }
}

namespace Motus.Fixtures.RunnerSuites.xUnit.Failures
{
    // The analyzer reports the parameter with no fixture behind it, which is what this class is for.
#pragma warning disable xUnit1041

    /// <summary>A constructor parameter that is no fixture: every test of the class fails, naming it.</summary>
    public class UnresolvedParameterTests(UnresolvedParameterTests.NotAFixture notAFixture)
    {
        public sealed class NotAFixture;

        [Fact]
        public void NeverRuns() => Assert.NotNull(notAFixture);
    }

#pragma warning restore xUnit1041

    public sealed class ThrowingFixture
    {
        public ThrowingFixture() => throw new InvalidOperationException("fixture failed as intended");
    }

    /// <summary>A class fixture that cannot be built: every test of the class fails with its error.</summary>
    public class FailingFixtureTests(ThrowingFixture fixture) : IClassFixture<ThrowingFixture>
    {
        [Fact]
        public void First() => Assert.NotNull(fixture);

        [Fact]
        public void Second() => Assert.NotNull(fixture);
    }
}

namespace Motus.Fixtures.RunnerSuites.xUnit.Serial
{
    /// <summary>Tests of one class share its fixtures, so they never run at the same time.</summary>
    public class NeverOverlapTests
    {
        private static int s_running;

        [Fact]
        public Task A() => RunAloneAsync();

        [Fact]
        public Task B() => RunAloneAsync();

        [Fact]
        public Task C() => RunAloneAsync();

        [Fact]
        public Task D() => RunAloneAsync();

        private static async Task RunAloneAsync()
        {
            var running = Interlocked.Increment(ref s_running);
            try
            {
                Assert.Equal(1, running);
                await Task.Delay(100);
            }
            finally
            {
                Interlocked.Decrement(ref s_running);
            }
        }
    }
}

namespace Motus.Fixtures.RunnerSuites.xUnit.Retry
{
    /// <summary>
    /// A class fixture that holds one of four slots, as BrowserContextFixture holds one of the four
    /// browser contexts allowed open at once. A fixture that is never disposed keeps its slot, and
    /// a fifth class then cannot get one.
    /// </summary>
    public sealed class SlotFixture : IAsyncLifetime
    {
        private static readonly SemaphoreSlim s_slots = new(4, 4);

        public async Task InitializeAsync()
        {
            if (!await s_slots.WaitAsync(TimeSpan.FromSeconds(5)))
                throw new InvalidOperationException("no slot left: a fixture from an earlier class was never disposed");
            Log.Write("Retry slot taken");
        }

        public Task DisposeAsync()
        {
            Log.Write("Retry slot returned");
            s_slots.Release();
            return Task.CompletedTask;
        }
    }

    /// <summary>A class whose only test always fails, so a run with retries runs it again.</summary>
    public abstract class RetriedTestsBase(SlotFixture fixture) : IClassFixture<SlotFixture>
    {
        [Fact]
        public void FailsEveryTime()
        {
            Assert.NotNull(fixture);
            throw new InvalidOperationException("failed on purpose");
        }
    }

    public class RetriedTests1(SlotFixture fixture) : RetriedTestsBase(fixture);

    public class RetriedTests2(SlotFixture fixture) : RetriedTestsBase(fixture);

    public class RetriedTests3(SlotFixture fixture) : RetriedTestsBase(fixture);

    public class RetriedTests4(SlotFixture fixture) : RetriedTestsBase(fixture);

    public class RetriedTests5(SlotFixture fixture) : RetriedTestsBase(fixture);

    public class RetriedTests6(SlotFixture fixture) : RetriedTestsBase(fixture);
}
