using Motus.Abstractions;
using Motus.Testing.NUnit;
using NUnit.Framework;

namespace Motus.Fixtures.NUnitTestBase;

/// <summary>
/// Tests that run at the same time on one fixture instance, which is what NUnit does with
/// <c>[Parallelizable(ParallelScope.All)]</c>. Each writes its own content to its page, waits while
/// the others write to theirs, and reads its content back.
/// </summary>
[Parallelizable(ParallelScope.All)]
public class ParallelPageFixture : MotusTestBase
{
    /// <summary>The number of contexts still open on the fixture's browser after its last test.</summary>
    public static int ContextsOpenAfterLastTest { get; private set; } = -1;

    [Test]
    public async Task WritesAndReadsBackItsOwnPage([Range(0, 7)] int n)
    {
        var page = Page;
        var context = Context;
        await page.SetContentAsync($"<p id=m>test {n}</p>");

        // Long enough for the other tests' setup to run while this one holds its page.
        await Task.Delay(300);

        Assert.That(Page, Is.SameAs(page));
        Assert.That(Context, Is.SameAs(context));
        Assert.That(page.Context, Is.SameAs(context));
        Assert.That(await Page.Locator("#m").TextContentAsync(), Is.EqualTo($"test {n}"));
    }

    // A derived class's one-time teardown runs before the base class closes the browser.
    [OneTimeTearDown]
    public void RecordContextsOpen() => ContextsOpenAfterLastTest = Browser.Contexts.Count;
}

/// <summary>
/// A fixture with no tests of its own, driven by hand outside the NUnit engine: its lifecycle
/// methods are called in turn on one instance, the way a host that runs a fixture's tests one after
/// another does. Outside the engine every test has the same id.
/// </summary>
public class HandDrivenFixture : MotusTestBase
{
    /// <summary>When set, every page the fixture opens fails as it is created.</summary>
    public bool FailNewPages { get; set; }

    // An unknown time zone is refused when it is applied to a new page, after the context exists.
    protected override ContextOptions? ContextOptions
        => FailNewPages ? base.ContextOptions! with { TimezoneId = "Not/A_Zone" } : base.ContextOptions;

    public IPage CurrentPage => Page;

    public IBrowserContext CurrentBrowserContext => Context;

    public IBrowser FixtureBrowser => Browser;
}
