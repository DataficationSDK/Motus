using System.Collections.Concurrent;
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

/// <summary>
/// One passing and one failing test, with a plugin whose reporter records what it hears about each.
/// </summary>
public class ReportedFixture : MotusTestBase
{
    public static ConcurrentQueue<string> Events { get; } = new();

    protected override LaunchOptions? LaunchOptions => new() { Plugins = [new ReportingPlugin()] };

    [Test]
    public Task Passes() => Page.SetContentAsync("<p>passes</p>");

    [Test]
    public void Fails() => Assert.Fail("intentional failure");

    private sealed class ReportingPlugin : IPlugin, IReporter
    {
        public string PluginId => "fixtures.reporting";
        public string Name => "Reporting";
        public string Version => "1.0.0";
        public string? Author => null;
        public string? Description => null;
        public Task OnLoadedAsync(IPluginContext context) { context.RegisterReporter(this); return Task.CompletedTask; }
        public Task OnUnloadedAsync() => Task.CompletedTask;
        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Task.CompletedTask;
        public Task OnTestStartAsync(TestInfo test) { Events.Enqueue($"start {test.TestName}"); return Task.CompletedTask; }
        public Task OnTestEndAsync(TestInfo test, TestResult result) { Events.Enqueue($"end {test.TestName} passed={result.Passed}"); return Task.CompletedTask; }
        public Task OnTestRunEndAsync(TestRunSummary summary) => Task.CompletedTask;
    }
}

/// <summary>
/// A fixture whose browser enforces accessibility audits, with a plugin whose reporter records
/// whether each test passed, driven by hand like <see cref="HandDrivenFixture"/> so that its
/// teardown can be watched failing.
/// </summary>
public class EnforcingAccessibilityFixture : MotusTestBase
{
    protected override LaunchOptions? LaunchOptions => new()
    {
        Accessibility = new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Enforce },
        Plugins = [new ReportingPlugin()],
    };

    /// <summary>Whether each test that ended was reported to plugin reporters as passed.</summary>
    public static ConcurrentQueue<bool> Reported { get; } = new();

    public IPage CurrentPage => Page;

    public IBrowser FixtureBrowser => Browser;

    private sealed class ReportingPlugin : IPlugin, IReporter
    {
        public string PluginId => "fixtures.accessibility-reporting";
        public string Name => "Accessibility reporting";
        public string Version => "1.0.0";
        public string? Author => null;
        public string? Description => null;
        public Task OnLoadedAsync(IPluginContext context) { context.RegisterReporter(this); return Task.CompletedTask; }
        public Task OnUnloadedAsync() => Task.CompletedTask;
        public Task OnTestRunStartAsync(TestSuiteInfo suite) => Task.CompletedTask;
        public Task OnTestStartAsync(TestInfo test) => Task.CompletedTask;
        public Task OnTestEndAsync(TestInfo test, TestResult result) { Reported.Enqueue(result.Passed); return Task.CompletedTask; }
        public Task OnTestRunEndAsync(TestRunSummary summary) => Task.CompletedTask;
    }
}
