using System.Collections.Concurrent;
using Motus.Abstractions;
using Motus.Testing.NUnit;
using NUnit.Framework;

namespace Motus.Fixtures.RunnerSuites.NUnit.PerTestPage;

// MotusTestBase keeps each test's context and page under NUnit's id for the test. Each test here
// checks that it got a page no other test had, and records the id it sees in setup and teardown
// and the outcome teardown sees. Six tests a fixture is more than the four contexts allowed open
// at once, so a context left open by one test would stop a later one from starting.

public abstract class PerTestPageFixtureBase : MotusTestBase
{
    private static readonly ConcurrentDictionary<IPage, byte> s_pages = new(ReferenceEqualityComparer.Instance);

    [SetUp]
    public void RecordSetUp() => Log.Write($"{GetType().Name} {TestContext.CurrentContext.Test.Name} id {TestContext.CurrentContext.Test.ID}");

    [TearDown]
    public void RecordTearDown()
    {
        Log.Write($"{GetType().Name} {TestContext.CurrentContext.Test.Name} id {TestContext.CurrentContext.Test.ID}");
        Log.Write($"{GetType().Name} {TestContext.CurrentContext.Test.Name} {TestContext.CurrentContext.Result.Outcome.Status}");
    }

    [Test]
    public Task First() => UseOwnPageAsync();

    [Test]
    public Task Second() => UseOwnPageAsync();

    [Test]
    public async Task FailsOnPurpose()
    {
        await UseOwnPageAsync();
        Assert.Fail("failed on purpose");
    }

    [Test]
    public Task Fourth() => UseOwnPageAsync();

    [Test]
    public Task Fifth() => UseOwnPageAsync();

    [Test]
    public Task Sixth() => UseOwnPageAsync();

    private async Task UseOwnPageAsync()
    {
        Assert.That(s_pages.TryAdd(Page, 0), Is.True, "this page was given to another test");
        Assert.That(Context.Pages, Has.Count.EqualTo(1));

        var title = $"{GetType().Name}-{TestContext.CurrentContext.Test.Name}";
        await Page.GotoAsync($"data:text/html,<title>{title}</title>");
        Assert.That(await Page.TitleAsync(), Is.EqualTo(title));
    }
}

[TestFixture]
public class PerTestPageFixtureA : PerTestPageFixtureBase;

[TestFixture]
public class PerTestPageFixtureB : PerTestPageFixtureBase;
