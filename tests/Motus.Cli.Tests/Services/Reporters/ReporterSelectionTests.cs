using Motus.Cli.Services.Reporters;

namespace Motus.Cli.Tests.Services.Reporters;

[TestClass]
public class ReporterSelectionTests
{
    private static readonly MotusReporterConfig Both = new(Default: ["junit:local.xml"], Ci: ["trx:ci.trx"]);

    private static readonly Func<string, string?> OnCi = name => name == "CI" ? "true" : null;
    private static readonly Func<string, string?> Locally = _ => null;

    [TestMethod]
    public void TheCommandLine_WinsEverywhere()
    {
        CollectionAssert.AreEqual(new[] { "html:r.html" }, ReporterSelection.Resolve(["html:r.html"], Both, OnCi));
        CollectionAssert.AreEqual(new[] { "html:r.html" }, ReporterSelection.Resolve(["html:r.html"], Both, Locally));
    }

    [TestMethod]
    public void Locally_TheDefaultListIsUsed()
        => CollectionAssert.AreEqual(new[] { "junit:local.xml" }, ReporterSelection.Resolve(null, Both, Locally));

    [TestMethod]
    public void OnABuildServer_TheCiListIsUsed()
        => CollectionAssert.AreEqual(new[] { "trx:ci.trx" }, ReporterSelection.Resolve(null, Both, OnCi));

    [TestMethod]
    public void OnABuildServer_WithoutACiList_TheDefaultListIsUsed()
        => CollectionAssert.AreEqual(
            new[] { "junit:local.xml" },
            ReporterSelection.Resolve(null, new MotusReporterConfig(Default: ["junit:local.xml"]), OnCi));

    [TestMethod]
    public void WithNothingConfigured_TheConsoleIsUsed()
    {
        CollectionAssert.AreEqual(new[] { "console" }, ReporterSelection.Resolve(null, null, OnCi));
        CollectionAssert.AreEqual(new[] { "console" }, ReporterSelection.Resolve(null, new MotusReporterConfig(Default: []), Locally));
    }
}
