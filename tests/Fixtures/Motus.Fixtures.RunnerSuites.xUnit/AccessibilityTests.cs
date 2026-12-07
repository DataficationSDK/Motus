using Motus.Abstractions;
using Motus.Testing.xUnit;
using Xunit;

namespace Motus.Fixtures.RunnerSuites.xUnit.Accessibility
{
    /// <summary>
    /// A test whose page has an image with no alt text, on a browser launched with the given
    /// accessibility mode, through BrowserContextFixture created for the test.
    /// </summary>
    public abstract class ImageWithoutAltTests<TBrowser> : IAsyncLifetime
        where TBrowser : SharedBrowserFixture, new()
    {
        private readonly TBrowser _browser = new();
        private BrowserContextFixture<TBrowser> _fixture = null!;

        public async Task InitializeAsync()
        {
            _fixture = new BrowserContextFixture<TBrowser>(_browser);
            await _fixture.InitializeAsync();
        }

        public async Task DisposeAsync()
        {
            try { await _fixture.DisposeAsync(); }
            finally { await _browser.DisposeAsync(); }
        }

        [Fact]
        public Task ImageWithoutAlt() => _fixture.Page.GotoAsync("data:text/html," + Uri.EscapeDataString(
            "<html lang=\"en\"><head><title>t</title></head><body><main><img src=\"x.png\"></main></body></html>"));
    }

    public sealed class EnforcingBrowser : SharedBrowserFixture
    {
        protected override LaunchOptions? LaunchOptions => new()
        {
            Accessibility = new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Enforce },
        };
    }

    public sealed class WarningBrowser : SharedBrowserFixture
    {
        protected override LaunchOptions? LaunchOptions => new()
        {
            Accessibility = new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Warn },
        };
    }

    public sealed class EnforceTests : ImageWithoutAltTests<EnforcingBrowser>;

    public sealed class WarnTests : ImageWithoutAltTests<WarningBrowser>;
}
