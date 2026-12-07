using System.CommandLine;
using Motus.Cli.Commands;

namespace Motus.Cli.Tests.Commands;

/// <summary>
/// Pins that the commands take what the command line leaves out from the configuration, and that
/// a value that cannot work, from either place, ends the command with one line on standard error
/// before any browser or test starts.
/// </summary>
[TestClass]
public class ConfiguredDefaultsCommandTests
{
    // Nothing listens here, so a command that went as far as connecting would fail on that instead.
    private const string NoBrowser = "ws://127.0.0.1:1/devtools/browser/none";

    private static async Task<(int Exit, string Stderr)> RunAsync(Command command, params string[] args)
    {
        var captured = new StringWriter();
        var original = Console.Error;
        try
        {
            Console.SetError(captured);
            var exit = await command.Parse(args).InvokeAsync();
            return (exit, captured.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    private static void AssertOneLine(string stderr, string expected)
    {
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.AreEqual(1, lines.Length, stderr);
        Assert.AreEqual(expected, lines[0]);
    }

    [TestMethod]
    public async Task Run_AReporterOnTheCommandLineThatNamesNoReporter_EndsTheRun()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig());

        var (exit, stderr) = await RunAsync(RunCommand.Build(), "missing.dll", "--reporter", "console", "--reporter", "html");

        Assert.AreEqual(1, exit);
        AssertOneLine(stderr, "Error: Reporter 'html' needs a path, as in html:<path>.");
    }

    [TestMethod]
    public async Task Run_AReporterInTheConfigurationThatNamesNoReporter_EndsTheRun()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(
            Reporter: new MotusReporterConfig(Default: ["console", "csv:out.csv"], Ci: ["console", "csv:out.csv"])));

        var (exit, stderr) = await RunAsync(RunCommand.Build(), "missing.dll");

        Assert.AreEqual(1, exit);
        AssertOneLine(stderr, "Error: Unknown reporter format: csv");
    }

    [TestMethod]
    public async Task Record_AnUnknownFramework_FailsBeforeTheBrowser()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig());

        var (exit, stderr) = await RunAsync(RecordCommand.Build(), "--framework", "motus", "--connect", NoBrowser);

        Assert.AreEqual(1, exit);
        AssertOneLine(stderr, "Error: Unknown test framework 'motus'. Use mstest, xunit, nunit.");
    }

    [TestMethod]
    public async Task Record_AnUnknownFrameworkInTheConfiguration_FailsBeforeTheBrowser()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Recorder: new MotusRecorderConfig(Framework: "motus")));

        var (exit, stderr) = await RunAsync(RecordCommand.Build(), "--connect", NoBrowser);

        Assert.AreEqual(1, exit);
        AssertOneLine(stderr, "Error: Unknown test framework 'motus'. Use mstest, xunit, nunit.");
    }

    [TestMethod]
    public async Task Record_TheFrameworkOnTheCommandLine_WinsOverTheConfiguration()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Recorder: new MotusRecorderConfig(Framework: "nunit")));

        var (exit, stderr) = await RunAsync(RecordCommand.Build(), "--framework", "motus", "--connect", NoBrowser);

        Assert.AreEqual(1, exit);
        StringAssert.Contains(stderr, "'motus'");
    }

    [TestMethod]
    public void Record_Output_ComesFromTheCommandLineThenTheConfiguredDirectory()
    {
        var configured = new MotusRecorderConfig(Output: Path.Combine("tests", "recorded"));

        Assert.AreEqual("mine.cs", RecordCommand.ResolveOutput("mine.cs", configured));
        Assert.AreEqual(Path.Combine("tests", "recorded", "recorded-test.cs"), RecordCommand.ResolveOutput(null, configured));
        Assert.AreEqual("recorded-test.cs", RecordCommand.ResolveOutput(null, null));
        Assert.AreEqual("recorded-test.cs", RecordCommand.ResolveOutput(null, new MotusRecorderConfig(Output: "")));
    }

    [TestMethod]
    public void Record_SelectorPriority_IsReadAsACommaSeparatedList()
    {
        CollectionAssert.AreEqual(new[] { "data-testid", "css" }, RecordCommand.ParseSelectorPriority(" data-testid , css ")!.ToArray());
        Assert.IsNull(RecordCommand.ParseSelectorPriority(null));
        Assert.IsNull(RecordCommand.ParseSelectorPriority("  "));
    }
}

/// <summary>
/// Pins that motus codegen orders its selector strategies by the configuration when the command
/// line does not, and that a strategy name it does not know ends it with one line.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class CodegenConfiguredPriorityIntegrationTests
{
    private const string Page = """data:text/html,<button data-testid="go" id="go">Go</button>""";

    private string _output = null!;

    [TestInitialize]
    public void Setup()
        => _output = Path.Combine(Path.GetTempPath(), $"motus-codegen-priority-{Guid.NewGuid():N}");

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_output))
            Directory.Delete(_output, recursive: true);
    }

    private async Task<(int Exit, string Stderr)> CodegenAsync(params string[] extra)
    {
        var captured = new StringWriter();
        var original = Console.Error;
        try
        {
            Console.SetError(captured);
            var exit = await CodegenCommand.Build().Parse([Page, "--output", _output, .. extra]).InvokeAsync();
            return (exit, captured.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    [TestMethod]
    public async Task ThePriorityInTheConfiguration_IsUsed()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Recorder: new MotusRecorderConfig(SelectorPriority: ["css"])));

        var (exit, stderr) = await CodegenAsync();

        Assert.AreEqual(0, exit, stderr);
        var source = File.ReadAllText(Directory.GetFiles(_output, "*.g.cs").Single());
        StringAssert.Contains(source, "Locator(\"#go\")");
    }

    [TestMethod]
    public async Task ThePriorityOnTheCommandLine_WinsOverTheConfiguration()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Recorder: new MotusRecorderConfig(SelectorPriority: ["css"])));

        var (exit, stderr) = await CodegenAsync("--selector-priority", "data-testid");

        Assert.AreEqual(0, exit, stderr);
        var source = File.ReadAllText(Directory.GetFiles(_output, "*.g.cs").Single());
        StringAssert.Contains(source, "Locator(\"data-testid=go\")");
    }

    [TestMethod]
    public async Task AnUnknownStrategyName_EndsTheCommandWithOneLine()
    {
        using var _ = MotusConfigLoader.Use(new MotusRootConfig(Recorder: new MotusRecorderConfig(SelectorPriority: ["testid", "css"])));

        var (exit, stderr) = await CodegenAsync();

        Assert.AreEqual(1, exit);
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.AreEqual(1, lines.Length, stderr);
        StringAssert.StartsWith(lines[0], "Error: Unknown selector strategy 'testid' in the selector priority.");
    }
}
