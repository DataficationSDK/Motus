using System.Reflection;
using Motus.Abstractions;

namespace Motus.Tests.Testing;

/// <summary>
/// Runs fixtures built on <c>Motus.Testing.NUnit</c>'s <c>MotusTestBase</c>, from
/// Motus.Fixtures.NUnitTestBase: through NUnit's own runner for tests that run at the same time on one
/// instance, and by hand for a host that runs a fixture's tests one after another on one instance.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class NUnitMotusTestBaseIntegrationTests
{
    private const string FixtureNamespace = "Motus.Fixtures.NUnitTestBase.";

    private static readonly Lazy<Assembly> s_fixtures = new(LoadFixtures);

    [TestMethod]
    public void ParallelTestsOnOneInstance_EachUseTheirOwnPage()
    {
        var runner = new NUnit.Framework.Api.NUnitTestAssemblyRunner(new NUnit.Framework.Api.DefaultTestAssemblyBuilder());
        runner.Load(s_fixtures.Value, new Dictionary<string, object> { ["NumberOfTestWorkers"] = 4 });

        var filter = NUnit.Framework.Internal.TestFilter.FromXml(
            $"<filter><class>{FixtureNamespace}ParallelPageFixture</class></filter>");
        var result = runner.Run(NUnit.Framework.Internal.TestListener.NULL, filter);

        var failures = Failures(result).ToList();
        Assert.AreEqual(0, failures.Count, string.Join(" | ", failures));
        Assert.AreEqual(8, result.PassCount);

        var open = s_fixtures.Value.GetType(FixtureNamespace + "ParallelPageFixture")!
            .GetProperty("ContextsOpenAfterLastTest")!.GetValue(null);
        Assert.AreEqual(0, open, "every test's context should be closed by its own teardown");
    }

    [TestMethod]
    public async Task SuccessiveTestsOnOneInstance_EachGetAFreshPage()
    {
        dynamic fixture = NewHandDrivenFixture();
        await fixture.OneTimeSetUp();
        try
        {
            await fixture.SetUp();
            IPage first = fixture.CurrentPage;
            await fixture.TearDown();

            Assert.IsTrue(first.IsClosed);
            Assert.ThrowsException<InvalidOperationException>(() => { IPage _ = fixture.CurrentPage; });

            await fixture.SetUp();
            IPage second = fixture.CurrentPage;
            Assert.AreNotSame(first, second);
            await second.SetContentAsync("<p id=m>second</p>");
            Assert.AreEqual("second", await second.Locator("#m").TextContentAsync());
            await fixture.TearDown();

            IBrowser browser = fixture.FixtureBrowser;
            Assert.AreEqual(0, browser.Contexts.Count);
        }
        finally
        {
            await fixture.OneTimeTearDown();
        }
    }

    [TestMethod]
    public async Task SetUpThatFails_LeavesNoContextOpenAndNothingForTheNextTest()
    {
        dynamic fixture = NewHandDrivenFixture();
        await fixture.OneTimeSetUp();
        try
        {
            IBrowser browser = fixture.FixtureBrowser;

            fixture.FailNewPages = true;
            var failed = false;
            try { await fixture.SetUp(); }
            catch (Exception) { failed = true; }

            Assert.IsTrue(failed, "a page with an unknown time zone should fail to open");
            Assert.AreEqual(0, browser.Contexts.Count, "the contexts of the failed attempts should be closed");
            Assert.ThrowsException<InvalidOperationException>(() => { IPage _ = fixture.CurrentPage; });

            fixture.FailNewPages = false;
            await fixture.SetUp();
            IPage page = fixture.CurrentPage;
            await page.SetContentAsync("<p id=m>after</p>");
            Assert.AreEqual("after", await page.Locator("#m").TextContentAsync());
            await fixture.TearDown();

            Assert.AreEqual(0, browser.Contexts.Count);
        }
        finally
        {
            await fixture.OneTimeTearDown();
        }
    }

    [TestMethod]
    public async Task SetUpAfterATestWhoseTearDownNeverRan_ClosesTheContextLeftBehind()
    {
        dynamic fixture = NewHandDrivenFixture();
        await fixture.OneTimeSetUp();
        try
        {
            IBrowser browser = fixture.FixtureBrowser;

            await fixture.SetUp();
            IBrowserContext abandoned = fixture.CurrentBrowserContext;

            await fixture.SetUp();
            IBrowserContext next = fixture.CurrentBrowserContext;

            Assert.AreNotSame(abandoned, next);
            CollectionAssert.AreEqual(new[] { next }, browser.Contexts.ToArray());

            await fixture.TearDown();
            Assert.AreEqual(0, browser.Contexts.Count);
        }
        finally
        {
            await fixture.OneTimeTearDown();
        }
    }

    [TestMethod]
    public void PluginReporter_HearsEachTestStartAndEnd_WithItsOutcome()
    {
        var runner = new NUnit.Framework.Api.NUnitTestAssemblyRunner(new NUnit.Framework.Api.DefaultTestAssemblyBuilder());
        runner.Load(s_fixtures.Value, new Dictionary<string, object>());
        runner.Run(NUnit.Framework.Internal.TestListener.NULL, NUnit.Framework.Internal.TestFilter.FromXml(
            $"<filter><class>{FixtureNamespace}ReportedFixture</class></filter>"));

        var events = ((IEnumerable<string>)s_fixtures.Value.GetType(FixtureNamespace + "ReportedFixture")!
            .GetProperty("Events")!.GetValue(null)!).Order(StringComparer.Ordinal).ToArray();
        var test = FixtureNamespace + "ReportedFixture.";
        CollectionAssert.AreEqual(
            new[] { $"end {test}Fails passed=False", $"end {test}Passes passed=True", $"start {test}Fails", $"start {test}Passes" },
            events);
    }

    [TestMethod]
    public async Task EnforcedAccessibilityViolation_FailsTearDownAfterTheContextIsClosed()
    {
        dynamic fixture = Activator.CreateInstance(
            s_fixtures.Value.GetType(FixtureNamespace + "EnforcingAccessibilityFixture", throwOnError: true)!)!;
        await fixture.OneTimeSetUp();
        try
        {
            IBrowser browser = fixture.FixtureBrowser;

            await fixture.SetUp();
            IPage page = fixture.CurrentPage;
            await page.GotoAsync("data:text/html," + Uri.EscapeDataString(
                "<html lang=\"en\"><head><title>t</title></head><body><main><img src=\"x.png\"></main></body></html>"));

            var failure = await Assert.ThrowsExceptionAsync<MotusAssertionException>(() => (Task)fixture.TearDown());

            StringAssert.Contains(failure.Message, "a11y-alt-text");
            Assert.AreEqual(0, browser.Contexts.Count, "the context is closed before the test is failed");
            Assert.ThrowsException<InvalidOperationException>(() => { IPage _ = fixture.CurrentPage; });
            var reported = (IEnumerable<bool>)s_fixtures.Value.GetType(FixtureNamespace + "EnforcingAccessibilityFixture")!
                .GetProperty("Reported")!.GetValue(null)!;
            CollectionAssert.AreEqual(new[] { false }, reported.ToArray(), "plugin reporters hear the test as failed");
        }
        finally
        {
            await fixture.OneTimeTearDown();
        }
    }

    private static object NewHandDrivenFixture()
        => Activator.CreateInstance(s_fixtures.Value.GetType(FixtureNamespace + "HandDrivenFixture", throwOnError: true)!)!;

    /// <summary>Every test and fixture in the result that did not pass, with NUnit's message.</summary>
    private static IEnumerable<string> Failures(NUnit.Framework.Interfaces.ITestResult result)
    {
        if (result.ResultState.Status == NUnit.Framework.Interfaces.TestStatus.Failed
            && (!result.HasChildren || result.ResultState.Site != NUnit.Framework.Interfaces.FailureSite.Child))
        {
            yield return $"{result.FullName}: {result.Message}";
        }

        foreach (var child in result.Children)
        {
            foreach (var failure in Failures(child))
                yield return failure;
        }
    }

    private static Assembly LoadFixtures()
    {
        var output = typeof(NUnitMotusTestBaseIntegrationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "NUnitTestBaseFixtureOutput").Value!;
        var path = Path.GetFullPath(Path.Combine(output, $"net{Environment.Version.Major}.0", "Motus.Fixtures.NUnitTestBase.dll"));
        return Assembly.LoadFrom(path);
    }
}
