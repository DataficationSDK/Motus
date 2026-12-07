using Motus.Abstractions;

namespace Motus.Tests.Config;

[TestClass]
public class AccessibilityConfigMergeTests
{
    private static AccessibilityOptions Merge(string json, Func<string, string?>? env = null)
    {
        var config = MotusConfigLoader.LoadFrom(json, env ?? (_ => null));
        return ConfigMerge.ApplyConfig(new LaunchOptions(), config).Accessibility!;
    }

    [TestMethod]
    [DataRow("off", AccessibilityMode.Off)]
    [DataRow("Warn", AccessibilityMode.Warn)]
    [DataRow("ENFORCE", AccessibilityMode.Enforce)]
    public void Mode_NamedInTheFile_IsApplied(string mode, AccessibilityMode expected)
    {
        var options = Merge($$"""{ "accessibility": { "enable": true, "mode": "{{mode}}" } }""");

        Assert.AreEqual(expected, options.Mode);
    }

    [TestMethod]
    [DataRow("strict")]
    [DataRow("7")]
    public void Mode_ThatNamesNoMode_KeepsTheDefault(string mode)
    {
        var options = Merge($$"""{ "accessibility": { "enable": true, "mode": "{{mode}}" } }""");

        Assert.AreEqual(AccessibilityMode.Enforce, options.Mode, "a typo must not switch auditing off");
    }

    [TestMethod]
    public void Mode_FromTheEnvironment_OutranksTheFile()
    {
        var options = Merge(
            """{ "accessibility": { "enable": true, "mode": "enforce" } }""",
            name => name == "MOTUS_ACCESSIBILITY_MODE" ? "off" : null);

        Assert.AreEqual(AccessibilityMode.Off, options.Mode);
    }

    [TestMethod]
    public void IncludeWarnings_FromTheFile_IsApplied()
    {
        var options = Merge("""{ "accessibility": { "enable": true, "includeWarnings": false } }""");

        Assert.IsFalse(options.IncludeWarnings);
    }

    [TestMethod]
    public void OptionsSetInCode_OutrankTheFileAndTheEnvironment()
    {
        var config = MotusConfigLoader.LoadFrom(
            """{ "accessibility": { "enable": true, "mode": "enforce" } }""",
            name => name == "MOTUS_ACCESSIBILITY_MODE" ? "enforce" : null);
        var inCode = new AccessibilityOptions { Enable = true, Mode = AccessibilityMode.Warn };

        var options = ConfigMerge.ApplyConfig(new LaunchOptions { Accessibility = inCode }, config);

        Assert.AreSame(inCode, options.Accessibility);
    }
}
