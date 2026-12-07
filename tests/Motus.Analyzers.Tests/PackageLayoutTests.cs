using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Motus.Analyzers.Analyzers;

namespace Motus.Analyzers.Tests;

/// <summary>
/// Checks the packages the build produces rather than the project output. The compiler only runs
/// analyzers and generators that a package places under analyzers/dotnet/cs, and a package that puts
/// them anywhere else still restores and builds cleanly, so nothing but these tests would notice.
/// </summary>
[TestClass]
public class PackageLayoutTests
{
    private const string AnalyzerEntry = "analyzers/dotnet/cs/Motus.Analyzers.dll";
    private const string GeneratorEntry = "analyzers/dotnet/cs/Motus.Codegen.dll";

    [TestMethod]
    public void AnalyzersPackage_PlacesAnalyzersWhereTheCompilerLoadsThem()
    {
        using var package = OpenPackage("MotusAnalyzersPackage");
        var entries = package.Entries.Select(e => e.FullName).ToList();

        CollectionAssert.Contains(entries, AnalyzerEntry, "Entries: " + string.Join(", ", entries));
        Assert.IsFalse(
            entries.Any(e => e.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)),
            "A lib folder makes the analyzer DLL an ordinary compile reference. Entries: " + string.Join(", ", entries));
    }

    [TestMethod]
    public void AnalyzersPackage_DeclaresNoDependenciesAndIsADevelopmentDependency()
    {
        using var package = OpenPackage("MotusAnalyzersPackage");
        var nuspec = ReadNuspec(package);

        var dependencies = nuspec.Descendants().Where(e => e.Name.LocalName == "dependency").ToList();
        Assert.AreEqual(0, dependencies.Count,
            "The compiler supplies Roslyn, so the package must not pull it into the consuming project: "
            + string.Join(", ", dependencies.Select(d => (string?)d.Attribute("id"))));

        var developmentDependency = nuspec.Descendants().SingleOrDefault(e => e.Name.LocalName == "developmentDependency");
        Assert.AreEqual("true", developmentDependency?.Value);
    }

    [TestMethod]
    public async Task AnalyzersPackage_PackagedAssemblyReportsDiagnostics()
    {
        using var package = OpenPackage("MotusAnalyzersPackage");
        var context = new AssemblyLoadContext("packaged-analyzers", isCollectible: true);
        try
        {
            var assembly = LoadEntry(package, AnalyzerEntry, context);

            // The compiler instantiates every type that carries [DiagnosticAnalyzer] for its language,
            // which is what this does with the assembly as it was packed.
            var analyzers = assembly.GetTypes()
                .Where(t => !t.IsAbstract && t.GetCustomAttributes<DiagnosticAnalyzerAttribute>()
                    .Any(a => a.Languages.Contains(LanguageNames.CSharp)))
                .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
                .ToImmutableArray();

            Assert.AreEqual(CountTypes<DiagnosticAnalyzerAttribute>(typeof(NonAwaitedCallAnalyzer).Assembly), analyzers.Length);

            var source = """
                using System.Threading.Tasks;
                using Motus.Abstractions;

                public class Tests
                {
                    public async Task Run(IPage page)
                    {
                        page.Locator("#submit").ClickAsync();
                        await Task.Delay(2000);
                    }
                }
                """;

            var diagnostics = await AnalyzerTestHelper.CreateCompilation(source)
                .WithAnalyzers(analyzers)
                .GetAnalyzerDiagnosticsAsync();
            var ids = diagnostics.Select(d => d.Id).ToList();

            CollectionAssert.Contains(ids, DiagnosticIds.NonAwaitedCall);
            CollectionAssert.Contains(ids, DiagnosticIds.HardcodedDelay);
        }
        finally
        {
            context.Unload();
        }
    }

    [TestMethod]
    public void AnalyzersPackage_PackagedAssemblyCarriesTheCodeFixes()
    {
        using var package = OpenPackage("MotusAnalyzersPackage");
        var context = new AssemblyLoadContext("packaged-code-fixes", isCollectible: true);
        try
        {
            var assembly = LoadEntry(package, AnalyzerEntry, context);

            var fixable = assembly.GetTypes()
                .Where(t => !t.IsAbstract && t.GetCustomAttributes<ExportCodeFixProviderAttribute>().Any())
                .Select(t => (CodeFixProvider)Activator.CreateInstance(t)!)
                .SelectMany(f => f.FixableDiagnosticIds)
                .ToList();

            Assert.AreEqual(CountTypes<ExportCodeFixProviderAttribute>(typeof(NonAwaitedCallAnalyzer).Assembly), fixable.Count);
            CollectionAssert.Contains(fixable, DiagnosticIds.NonAwaitedCall);
            CollectionAssert.Contains(fixable, DiagnosticIds.HardcodedDelay);
            CollectionAssert.Contains(fixable, DiagnosticIds.MissingDisposal);
        }
        finally
        {
            context.Unload();
        }
    }

    [TestMethod]
    public void AbstractionsPackage_CarriesTheSourceGeneratorAsAnAnalyzer()
    {
        // Plugin discovery reaches users through this copy of the generator, not through a package
        // of its own.
        using var package = OpenPackage("MotusAbstractionsPackage");

        CollectionAssert.Contains(package.Entries.Select(e => e.FullName).ToList(), GeneratorEntry);
    }

    private static ZipArchive OpenPackage(string metadataKey)
    {
        var path = typeof(PackageLayoutTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == metadataKey).Value!;
        path = Path.GetFullPath(path);

        Assert.IsTrue(File.Exists(path), $"Expected the build to have produced the package at {path}.");
        return ZipFile.OpenRead(path);
    }

    private static XDocument ReadNuspec(ZipArchive package)
    {
        var entry = package.Entries.Single(e =>
            !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private static Assembly LoadEntry(ZipArchive package, string entryName, AssemblyLoadContext context)
    {
        var entry = package.GetEntry(entryName);
        Assert.IsNotNull(entry, $"The package has no {entryName}.");

        // Loaded from memory so no file is held open. Roslyn itself still resolves from the default
        // context, which keeps the analyzer types compatible with the compilation below.
        using var buffer = new MemoryStream();
        using (var stream = entry.Open())
            stream.CopyTo(buffer);
        buffer.Position = 0;
        return context.LoadFromStream(buffer);
    }

    private static int CountTypes<TAttribute>(Assembly assembly) where TAttribute : Attribute =>
        assembly.GetTypes().Count(t => !t.IsAbstract && t.GetCustomAttributes<TAttribute>().Any());
}
