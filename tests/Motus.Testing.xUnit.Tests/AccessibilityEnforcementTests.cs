using Motus.Abstractions;
using Xunit;

namespace Motus.Testing.xUnit.Tests;

/// <summary>
/// Under xUnit the context fixture is told nothing about individual tests, so it acts on the
/// accessibility mode when it is disposed: after the last test of a class, or after each test when
/// the test class creates the fixture itself.
/// </summary>
[Trait("TestCategory", "Integration")]
public class AccessibilityEnforcementTests
{
    private static readonly string ImageWithoutAlt = "data:text/html," + Uri.EscapeDataString(
        "<html lang=\"en\"><head><title>Errors</title></head><body><main><h1>Products</h1><img src=\"hero.png\"></main></body></html>");

    [Fact]
    public async Task Dispose_FailsWhenViolationsCountAndStillClosesTheContext()
    {
        // motus run runs this assembly too, and there the runner judges a test's violations and the
        // fixture stands aside. The body runs outside the runner's collection, so it meets the
        // fixture as dotnet test does under either runner.
        Task body;
        using (ExecutionContext.SuppressFlow())
            body = Task.Run(DisposeFailsAsync);
        await body;
    }

    private static async Task DisposeFailsAsync()
    {
        var browser = new EnforcingBrowser();
        try
        {
            var fixture = new BrowserContextFixture<EnforcingBrowser>(browser);
            await fixture.InitializeAsync();
            var context = fixture.Context;
            await fixture.Page.GotoAsync(ImageWithoutAlt);

            var failure = await Assert.ThrowsAsync<MotusAssertionException>(fixture.DisposeAsync);

            Assert.Contains("a11y-alt-text", failure.Message);
            Assert.DoesNotContain(context, context.Browser.Contexts);
        }
        finally
        {
            await browser.DisposeAsync();
        }
    }

    public sealed class EnforcingBrowser : SharedBrowserFixture
    {
        protected override LaunchOptions? LaunchOptions => new()
        {
            Accessibility = new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Enforce },
        };
    }
}
