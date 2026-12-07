using Motus.Abstractions;
using Motus.Testing;
using Motus.Testing.MSTest;

namespace Motus.Tests.Accessibility;

/// <summary>
/// The accessibility mode and <c>IncludeWarnings</c> decide, through the audit hook, which
/// violations fail a test, and the test framework base classes act on that decision.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class AccessibilityEnforcementIntegrationTests
{
    // One error (a11y-alt-text) and nothing else.
    private static readonly string ErrorPage = DataUrl(
        "<html lang=\"en\"><head><title>Errors</title></head><body><main><h1>Products</h1><img src=\"hero.png\"></main></body></html>");

    // Two warnings (a11y-missing-landmark, a11y-heading-hierarchy) and no errors.
    private static readonly string WarningPage = DataUrl(
        "<html lang=\"en\"><head><title>Warnings</title></head><body><h1>Products</h1><h3>Featured</h3><p>Text</p></body></html>");

    private IBrowser? _browser;

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_browser is not null)
            await _browser.DisposeAsync();
    }

    [TestMethod]
    public async Task Off_RunsNoAuditEvenWhenEnabled()
    {
        var (_, page) = await OpenAsync(new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Off });

        await page.GotoAsync(ErrorPage);

        Assert.IsNull(((Motus.Page)page).LastAccessibilityAudit, "Off must keep the hook from auditing");
    }

    [TestMethod]
    public async Task Enforce_FailsTheTestOnAnError()
    {
        var (context, page) = await OpenAsync(new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Enforce });

        await page.GotoAsync(ErrorPage);
        var failure = AccessibilityEnforcementCheck.Evaluate(context);

        Assert.IsInstanceOfType<MotusAssertionException>(failure);
        StringAssert.StartsWith(failure.Message, "Accessibility enforcement failed: 1 error-severity violation(s) detected.");
        StringAssert.Contains(failure.Message, "a11y-alt-text");
    }

    [TestMethod]
    public async Task Warn_AuditsButFailsNothing()
    {
        var (context, page) = await OpenAsync(new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Warn });

        await page.GotoAsync(ErrorPage);

        Assert.IsTrue(((Motus.Page)page).LastAccessibilityAudit?.Violations.Count > 0, "warn mode still audits");
        Assert.IsNull(AccessibilityEnforcementCheck.Evaluate(context));
    }

    [TestMethod]
    public async Task IncludeWarnings_DecidesWhetherWarningsFail()
    {
        var (withWarnings, withWarningsPage) = await OpenAsync(new AccessibilityOptions { Enable = true });
        await withWarningsPage.GotoAsync(WarningPage);

        var failure = AccessibilityEnforcementCheck.Evaluate(withWarnings);

        Assert.IsNotNull(failure, "IncludeWarnings defaults to true, so warnings fail in Enforce");
        StringAssert.StartsWith(failure.Message, "Accessibility enforcement failed: 2 warning-severity violation(s) detected.");

        await _browser!.DisposeAsync();
        var (errorsOnly, errorsOnlyPage) = await OpenAsync(new AccessibilityOptions { Enable = true, IncludeWarnings = false });
        await errorsOnlyPage.GotoAsync(WarningPage);

        Assert.IsNull(AccessibilityEnforcementCheck.Evaluate(errorsOnly));
    }

    [TestMethod]
    public async Task UnderMotusRun_TheRunnerGetsTheDecisionAndTheBaseClassesStandAside()
    {
        var (context, page) = await OpenAsync(new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Enforce });

        AccessibilityViolationSink.Begin();
        try
        {
            await page.GotoAsync(ErrorPage);

            Assert.AreEqual(new AccessibilityEnforcementResult(1, 0), AccessibilityViolationSink.Enforcement());
            Assert.IsNull(AccessibilityEnforcementCheck.Evaluate(context), "motus run fails the test itself");
        }
        finally
        {
            AccessibilityViolationSink.End();
        }
    }

    [TestMethod]
    public async Task MSTestBase_FailsTheTestFromItsCleanupAndStillClosesTheContext()
    {
        var test = new EnforcingTests();
        await test.MotusTestInitialize();
        await test.OpenAsync(ErrorPage);
        var context = test.CurrentContext;

        var failure = await Assert.ThrowsExceptionAsync<MotusAssertionException>(test.MotusTestCleanup);

        StringAssert.Contains(failure.Message, "a11y-alt-text");
        CollectionAssert.DoesNotContain(context.Browser.Contexts.ToList(), context,
            "the context is closed before the test is failed");
    }

    // Not [TestClass]: run by hand above, so that its cleanup can be watched failing.
    private sealed class EnforcingTests : MotusTestBase
    {
        protected override LaunchOptions? LaunchOptions => new()
        {
            Accessibility = new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Enforce },
        };

        public IBrowserContext CurrentContext => Context;

        public Task OpenAsync(string url) => Page.GotoAsync(url);
    }

    private async Task<(IBrowserContext Context, IPage Page)> OpenAsync(AccessibilityOptions accessibility)
    {
        try
        {
            _browser = await MotusLauncher.LaunchAsync(new LaunchOptions { Headless = true, Accessibility = accessibility });
        }
        catch (FileNotFoundException)
        {
            Assert.Inconclusive("No browser found; skipping integration tests.");
        }

        var context = await _browser!.NewContextAsync();
        return (context, await context.NewPageAsync());
    }

    private static string DataUrl(string html) => "data:text/html," + Uri.EscapeDataString(html);
}
