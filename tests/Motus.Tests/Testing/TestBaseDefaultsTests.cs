using Motus.Abstractions;
using Motus.Testing;
using Motus.Testing.MSTest;

namespace Motus.Tests.Testing;

[TestClass]
public class TestBaseDefaultsTests
{
    // Not [TestClass]: exists only to read the options the base class gives a test.
    private sealed class NoOverride : MotusTestBase
    {
        public ContextOptions? Options => ContextOptions;
    }

    [TestMethod]
    public void ConfiguredViewport_IsTheDefault()
    {
        var config = MotusConfigLoader.LoadFrom("""{ "context": { "viewport": { "width": 1280, "height": 720 } } }""", _ => null);

        Assert.AreEqual(new ViewportSize(1280, 720), TestBaseDefaults.ContextOptionsFor(config).Viewport);
    }

    [TestMethod]
    public void NoConfiguredViewport_FallsBackTo1024x768()
    {
        var config = MotusConfigLoader.LoadFrom(null, _ => null);

        Assert.AreEqual(new ViewportSize(1024, 768), TestBaseDefaults.ContextOptionsFor(config).Viewport);
    }

    [TestMethod]
    public void ViewportWithOnlyAWidth_FallsBackTo1024x768()
    {
        var config = MotusConfigLoader.LoadFrom("""{ "context": { "viewport": { "width": 1280 } } }""", _ => null);

        Assert.AreEqual(new ViewportSize(1024, 768), TestBaseDefaults.ContextOptionsFor(config).Viewport);
    }

    [TestMethod]
    public void OtherContextSettings_AreLeftForTheMergeToFillIn()
    {
        var config = MotusConfigLoader.LoadFrom("""{ "context": { "locale": "fr-FR", "colorScheme": "dark" } }""", _ => null);

        var options = TestBaseDefaults.ContextOptionsFor(config);

        Assert.IsNull(options.Locale);
        Assert.IsNull(options.ColorScheme);
    }

    [TestMethod]
    public void MSTestBaseClass_DefaultsToTheConfiguredViewport()
    {
        var expected = TestBaseDefaults.ContextOptionsFor(MotusConfigLoader.Config).Viewport;

        Assert.AreEqual(expected, new NoOverride().Options?.Viewport);
    }
}
