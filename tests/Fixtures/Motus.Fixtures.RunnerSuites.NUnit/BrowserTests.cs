using Motus.Testing.NUnit;
using NUnit.Framework;

namespace Motus.Fixtures.RunnerSuites.NUnit.Browser;

// Fixtures built on MotusTestBase, which launches its browser in an instance [OneTimeSetUp] and
// closes it in [OneTimeTearDown]. Each fixture gets a browser of its own and a fresh context and
// page for each test.

public abstract class BrowserFixtureBase : MotusTestBase
{
    [Test]
    public async Task ShowsATitle()
    {
        await Page.GotoAsync($"data:text/html,<title>{GetType().Name}</title>");
        Assert.That(await Page.TitleAsync(), Is.EqualTo(GetType().Name));
    }

    [Test]
    public async Task GetsAFreshPage()
    {
        await Page.GotoAsync("data:text/html,<p id=p>fresh</p>");
        Assert.That(await Page.Locator("#p").TextContentAsync(), Is.EqualTo("fresh"));
    }
}

[TestFixture]
public class BrowserFixtureA : BrowserFixtureBase;

[TestFixture]
public class BrowserFixtureB : BrowserFixtureBase;
