using System.CommandLine;
using System.CommandLine.Parsing;
using Motus.Cli.Commands;

namespace Motus.Cli.Tests.Commands;

[TestClass]
public class RunCommandTests
{
    private static readonly Command Cmd = RunCommand.Build();

    [TestMethod]
    public void Parse_NoArgs_NoErrors()
    {
        var result = Cmd.Parse("");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_WithAssembly_NoErrors()
    {
        var result = Cmd.Parse("tests.dll");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_MultipleAssemblies_NoErrors()
    {
        var result = Cmd.Parse("a.dll b.dll c.dll");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_FilterOption_NoErrors()
    {
        var result = Cmd.Parse("tests.dll --filter SomeTest");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_ReporterOption_NoErrors()
    {
        var result = Cmd.Parse("tests.dll --reporter junit:results.xml");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_WorkersOption_NoErrors()
    {
        var result = Cmd.Parse("tests.dll --workers 4");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_VisualFlag_NoErrors()
    {
        var result = Cmd.Parse("tests.dll --visual");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_CoverageFlag_NoErrors()
    {
        var result = Cmd.Parse("tests.dll --coverage");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_CoverageHtmlFormat_NoErrors()
    {
        var result = Cmd.Parse("tests.dll --coverage html:./out");
        Assert.AreEqual(0, result.Errors.Count);
    }

    [TestMethod]
    public void Parse_CoverageRepeated_BindsAllValues()
    {
        var result = Cmd.Parse("tests.dll --coverage console --coverage html:./out --coverage cobertura:./c.xml");
        Assert.AreEqual(0, result.Errors.Count);
        var coverageOpt = (Option<string[]?>)Cmd.Options.Single(o => o.Name == "--coverage");
        var assembliesArg = (Argument<string[]>)Cmd.Arguments.Single(a => a.Name == "assemblies");
        CollectionAssert.AreEqual(new[] { "console", "html:./out", "cobertura:./c.xml" }, result.GetValue(coverageOpt));
        CollectionAssert.AreEqual(new[] { "tests.dll" }, result.GetValue(assembliesArg));
    }

    /// <summary>
    /// A value that names no mode stops the run with one line on standard error, before it can
    /// turn the audits on with a mode nothing understands.
    /// </summary>
    [TestMethod]
    public async Task Invoke_UnknownA11yMode_FailsWithOneLine()
    {
        var enableBefore = Environment.GetEnvironmentVariable("MOTUS_ACCESSIBILITY_ENABLE");
        var modeBefore = Environment.GetEnvironmentVariable("MOTUS_ACCESSIBILITY_MODE");
        var captured = new StringWriter();
        var original = Console.Error;
        int exit;
        try
        {
            Console.SetError(captured);
            exit = await Cmd.Parse("tests.dll --a11y strict").InvokeAsync();
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.AreEqual(1, exit);
        Assert.AreEqual(
            "Error: Unknown --a11y 'strict'. Use 'off', 'warn' or 'enforce'.",
            captured.ToString().TrimEnd());
        Assert.AreEqual(enableBefore, Environment.GetEnvironmentVariable("MOTUS_ACCESSIBILITY_ENABLE"));
        Assert.AreEqual(modeBefore, Environment.GetEnvironmentVariable("MOTUS_ACCESSIBILITY_MODE"));
    }
}
