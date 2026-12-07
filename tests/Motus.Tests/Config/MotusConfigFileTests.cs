using Motus.Abstractions;

namespace Motus.Tests.Config;

/// <summary>
/// Pins how a hand-written motus.config.json is read: what it may contain, what happens to a file
/// that cannot be read, and that the environment applies either way.
/// </summary>
[TestClass]
public class MotusConfigFileTests
{
    private string _directory = null!;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"motus-config-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private string WriteFile(string json)
    {
        var path = Path.Combine(_directory, "motus.config.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static Func<string, string?> Env(params (string Name, string Value)[] variables)
        => name => variables.FirstOrDefault(v => v.Name == name).Value;

    [TestMethod]
    public void CommentsAndTrailingCommas_AreAccepted()
    {
        var json = """
        {
            // French for the checkout tests
            "context": { "locale": "fr-FR", },
            /* and a longer wait */
            "assertions": { "timeout": 8000 },
        }
        """;

        var config = MotusConfigLoader.LoadFrom(json, _ => null);

        Assert.AreEqual("fr-FR", config.Context!.Locale);
        Assert.AreEqual(8000, config.Assertions!.Timeout);
    }

    [TestMethod]
    public void NamesInAnyCase_AreAccepted()
    {
        var json = """{ "Launch": { "Headless": false }, "CONTEXT": { "LOCALE": "fr-FR" } }""";

        var config = MotusConfigLoader.LoadFrom(json, _ => null);

        Assert.AreEqual(false, config.Launch!.Headless);
        Assert.AreEqual("fr-FR", config.Context!.Locale);
    }

    [TestMethod]
    public void AFileThatDoesNotParse_IsReportedAndTheEnvironmentStillApplies()
    {
        var path = WriteFile("""{ "launch": { "headless": "true" }, "context": { "locale": "fr-FR" } }""");
        var warnings = new List<string>();

        var config = MotusConfigLoader.LoadFile(path, Env(("MOTUS_LOCALE", "de-DE")), warnings.Add);

        Assert.IsNull(config.Launch);
        Assert.AreEqual("de-DE", config.Context!.Locale);
        Assert.AreEqual(1, warnings.Count, string.Join(Environment.NewLine, warnings));
        StringAssert.Contains(warnings[0], path);
        StringAssert.Contains(warnings[0], "headless");
    }

    [TestMethod]
    public void AFileThatCannotBeRead_IsReportedAndTheEnvironmentStillApplies()
    {
        // A directory where the file should be cannot be read as one, on every platform.
        var path = Path.Combine(_directory, "motus.config.json");
        Directory.CreateDirectory(path);
        var warnings = new List<string>();

        var config = MotusConfigLoader.LoadFile(path, Env(("MOTUS_HEADLESS", "false")), warnings.Add);

        Assert.AreEqual(false, config.Launch!.Headless);
        Assert.AreEqual(1, warnings.Count, string.Join(Environment.NewLine, warnings));
        StringAssert.Contains(warnings[0], path);
    }

    [TestMethod]
    public void KeysThatAreNotSettings_AreEachReported_AndTheRestOfTheFileApplies()
    {
        var path = WriteFile("""
        {
            "$schema": "./motus.schema.json",
            "launch": { "headles": false, "slowMo": 50 },
            "locator": { "timeout": 2000, "selectorPriority": ["css"] },
            "context": { "viewport": { "width": 800, "height": 600, "depth": 24 } },
            "reporters": ["console"]
        }
        """);
        var warnings = new List<string>();

        var config = MotusConfigLoader.LoadFile(path, _ => null, warnings.Add);

        Assert.AreEqual(50, config.Launch!.SlowMo);
        Assert.AreEqual(2000, config.Locator!.Timeout);
        Assert.AreEqual(800, config.Context!.Viewport!.Width);

        CollectionAssert.AreEqual(
            new[] { "launch.headles", "locator.selectorPriority", "context.viewport.depth", "reporters" },
            warnings.Select(w => w.Split('\'')[1]).ToArray(),
            string.Join(Environment.NewLine, warnings));
        Assert.IsTrue(warnings.All(w => w.Contains(path)));
    }

    [TestMethod]
    public void AFileWithOnlySettings_IsNotReported()
    {
        var path = WriteFile("""{ "Launch": { "headless": true }, "reporter": { "default": ["console"] } }""");
        var warnings = new List<string>();

        _ = MotusConfigLoader.LoadFile(path, _ => null, warnings.Add);
        _ = MotusConfigLoader.LoadFile(null, _ => null, warnings.Add);

        Assert.AreEqual(0, warnings.Count, string.Join(Environment.NewLine, warnings));
    }

    [TestMethod]
    public void RecordVideo_RecordsIntoTheDefaultDirectory()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Context: new MotusContextConfig(RecordVideo: true)));

        var options = ConfigMerge.ApplyConfig(new ContextOptions());

        Assert.AreEqual("test-results/videos", options.RecordVideo?.Dir);
    }

    [TestMethod]
    public void RecordVideo_LeavesRecordingSetInCodeAlone()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Context: new MotusContextConfig(RecordVideo: true)));
        var chosen = new RecordVideoOptions { Dir = "my-videos", Size = new ViewportSize(320, 240) };

        var options = ConfigMerge.ApplyConfig(new ContextOptions { RecordVideo = chosen });

        Assert.AreSame(chosen, options.RecordVideo);
    }

    [TestMethod]
    public void RecordVideo_False_RecordsNothing()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Context: new MotusContextConfig(RecordVideo: false)));

        var options = ConfigMerge.ApplyConfig(new ContextOptions());

        Assert.IsNull(options.RecordVideo);
    }
}
