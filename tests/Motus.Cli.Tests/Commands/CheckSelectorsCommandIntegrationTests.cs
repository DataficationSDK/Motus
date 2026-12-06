using System.Text.Json;
using Motus.Abstractions;
using Motus.Cli.Services;
using Motus.Selectors;

namespace Motus.Cli.Tests.Commands;

[TestClass]
[TestCategory("Integration")]
public class CheckSelectorsCommandIntegrationTests
{
    private static readonly string CwdOriginal = Directory.GetCurrentDirectory();
    private static bool s_browserAvailable;

    private string _workDir = null!;

    [ClassInitialize]
    public static async Task ClassSetup(TestContext _)
    {
        try
        {
            var probe = await MotusLauncher.LaunchAsync(new LaunchOptions { Headless = true });
            await probe.CloseAsync();
            s_browserAvailable = true;
        }
        catch (FileNotFoundException)
        {
            s_browserAvailable = false;
        }
    }

    [TestInitialize]
    public void Setup()
    {
        if (!s_browserAvailable)
            Assert.Inconclusive("No browser found; skipping integration tests.");

        _workDir = Path.Combine(Path.GetTempPath(), $"motus-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workDir);
        Directory.SetCurrentDirectory(_workDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        Directory.SetCurrentDirectory(CwdOriginal);
        try { Directory.Delete(_workDir, recursive: true); } catch { }
    }

    private void WriteSource(string filename, string body)
    {
        var src = $$"""
            class T {
                void M(dynamic page) {
            {{body}}
                }
            }
            """;
        File.WriteAllText(Path.Combine(_workDir, filename), src);
    }

    [TestMethod]
    public async Task Run_HealthySelector_ReportsHealthy()
    {
        WriteSource("Healthy.cs", "        page.GetByTestId(\"submit\");");
        var url = "data:text/html,<button data-testid='submit'>Submit</button>";

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, stderr, useColor: false);

        var code = await runner.RunAsync("*.cs", manifestPath: null, baseUrl: url, ci: false, jsonOutputPath: null, CancellationToken.None);

        Assert.AreEqual(0, code);
        StringAssert.Contains(stdout.ToString(), "HEALTHY");
        StringAssert.Contains(stdout.ToString(), "1 healthy");
    }

    [TestMethod]
    public async Task Run_BrokenSelector_ReportsBroken_NoCiExitZero()
    {
        WriteSource("Broken.cs", "        page.Locator(\"#does-not-exist\");");
        var url = "data:text/html,<p>nothing here</p>";

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: false, null, CancellationToken.None);

        Assert.AreEqual(0, code, "Without --ci, broken selectors should not fail the run");
        StringAssert.Contains(stdout.ToString(), "BROKEN");
    }

    [TestMethod]
    public async Task Run_BrokenSelector_WithCi_ReturnsOne()
    {
        WriteSource("BrokenCi.cs", "        page.Locator(\"#nope\");");
        var url = "data:text/html,<p>nothing</p>";

        var runner = new CheckSelectorsRunner(new StringWriter(), new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, null, CancellationToken.None);

        Assert.AreEqual(1, code);
    }

    [TestMethod]
    public async Task Run_AmbiguousSelector_ReportsAmbiguous()
    {
        WriteSource("Ambiguous.cs", "        page.Locator(\"button\");");
        var url = "data:text/html,<button>A</button><button>B</button>";

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: false, null, CancellationToken.None);

        Assert.AreEqual(0, code);
        StringAssert.Contains(stdout.ToString(), "AMBIGUOUS");
    }

    [TestMethod]
    public async Task Run_InterpolatedSelector_IsSkipped()
    {
        WriteSource("Interp.cs", "        var id = \"x\"; page.Locator($\"#{id}\");");
        var url = "data:text/html,<p>hi</p>";

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, null, CancellationToken.None);

        Assert.AreEqual(0, code, "Interpolated selectors must not count as broken under --ci");
        StringAssert.Contains(stdout.ToString(), "SKIPPED");
    }

    [TestMethod]
    public async Task Run_LaterArgumentsMatchingNothing_ReportBrokenAndFailCi()
    {
        // Each locator matches nothing, though the same call without its second argument
        // matches one element.
        WriteSource("NoMatch.cs", """
                    page.GetByRole("button", name: "Submit");
                    page.GetByText("save", exact: true);
                    page.GetByLabel("mail", exact: true);
                    page.Locator("button", new LocatorOptions { HasText = "Submit" });
            """);
        var url = "data:text/html,<button>Save</button><label>Email <input></label>";
        var jsonPath = Path.Combine(_workDir, "results.json");

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, jsonPath, CancellationToken.None);

        Assert.AreEqual(1, code, stdout.ToString());
        var results = JsonSerializer.Deserialize(
            await File.ReadAllTextAsync(jsonPath), CheckResultsJsonContext.Default.ListSelectorCheckResult)!;
        Assert.AreEqual(4, results.Count);
        foreach (var r in results)
        {
            Assert.AreEqual(SelectorCheckStatus.Broken, r.Status, $"line {r.SourceLine}");
            Assert.AreEqual(0, r.MatchCount, $"line {r.SourceLine}");
        }
        StringAssert.Contains(stdout.ToString(), "GetByRole(button, name: \"Submit\")");
        Assert.AreEqual("name: \"Submit\"", results[0].Arguments);
    }

    [TestMethod]
    public async Task Run_LaterArgumentsMatchingOne_ReportHealthy()
    {
        // Without their second argument, both calls match both buttons.
        WriteSource("OneMatch.cs", """
                    page.GetByText("Save", exact: true);
                    page.GetByRole("button", name: "Save");
            """);
        var url = "data:text/html,<button>Save</button><button>Save all</button>";

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, null, CancellationToken.None);

        Assert.AreEqual(0, code);
        StringAssert.Contains(stdout.ToString(), "2 healthy", stdout.ToString());
        Assert.IsFalse(stdout.ToString().Contains("AMBIGUOUS"), stdout.ToString());
    }

    [TestMethod]
    public async Task Run_LaterArgumentNotStatic_IsSkipped()
    {
        WriteSource("Variable.cs", """
                    var label = "Submit";
                    page.GetByRole("button", name: label);
            """);
        var url = "data:text/html,<button>Save</button>";

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, stderr, useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, null, CancellationToken.None);

        Assert.AreEqual(0, code, "A call that cannot be checked must not count as broken under --ci");
        StringAssert.Contains(stdout.ToString(), "SKIPPED");
        StringAssert.Contains(stdout.ToString(), "1 skipped");
        StringAssert.Contains(stderr.ToString(), "'name' argument to 'GetByRole'");
    }

    // Page-object helpers pass a parameter or a field as the later argument, which the parser
    // cannot read.
    private const string HelperCalls = """
                page.Locator("tr.order-row", new() { HasText = name });
                page.GetByRole("dialog", name: title);
                page.Locator("#checkout-submit", _slow);
                page.GetByLabel("Email", exact: exact);
        """;

    [TestMethod]
    public async Task Run_LaterArgumentNotStatic_MatchingNothingWithoutIt_ReportsBrokenAndFailsCi()
    {
        // None of the elements is on the page, so whatever the later arguments hold, each call
        // matches nothing.
        WriteSource("Helpers.cs", HelperCalls);
        var url = "data:text/html,<p>The page was redesigned.</p>";
        var jsonPath = Path.Combine(_workDir, "results.json");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, stderr, useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, jsonPath, CancellationToken.None);

        Assert.AreEqual(1, code, stdout.ToString());
        StringAssert.Contains(stdout.ToString(), "4 broken", stdout.ToString());
        var results = JsonSerializer.Deserialize(
            await File.ReadAllTextAsync(jsonPath), CheckResultsJsonContext.Default.ListSelectorCheckResult)!;
        Assert.AreEqual(4, results.Count);
        foreach (var r in results)
        {
            Assert.AreEqual(SelectorCheckStatus.Broken, r.Status, $"line {r.SourceLine}");
            Assert.AreEqual(0, r.MatchCount, $"line {r.SourceLine}");
            StringAssert.Contains(r.Note, "matched nothing even without its later arguments", $"line {r.SourceLine}");
        }
        StringAssert.Contains(results[1].Note, "'name' argument to 'GetByRole' cannot be read statically");
        StringAssert.Contains(stderr.ToString(), "reported broken if it then matches nothing");
    }

    [TestMethod]
    public async Task Run_LaterArgumentNotStatic_MatchingWithoutIt_IsSkipped()
    {
        // Each call matches one element without its later argument, and may or may not match
        // it with the argument, so none of them can be called healthy or broken.
        WriteSource("Helpers.cs", HelperCalls);
        var url = "data:text/html,<table><tr class='order-row'><td>Widget</td></tr></table>"
            + "<div role='dialog' aria-label='Confirm'>Sure?</div>"
            + "<button id='checkout-submit'>Pay</button><label>Email <input></label>";
        var jsonPath = Path.Combine(_workDir, "results.json");

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, jsonPath, CancellationToken.None);

        Assert.AreEqual(0, code, stdout.ToString());
        var results = JsonSerializer.Deserialize(
            await File.ReadAllTextAsync(jsonPath), CheckResultsJsonContext.Default.ListSelectorCheckResult)!;
        Assert.AreEqual(4, results.Count);
        foreach (var r in results)
        {
            Assert.AreEqual(SelectorCheckStatus.Skipped, r.Status, $"line {r.SourceLine}: {r.Note}");
            StringAssert.Contains(r.Note, "without its later arguments the call matched 1", $"line {r.SourceLine}");
        }
    }

    [TestMethod]
    public async Task Run_LocatorOptionsNotStatic_MatchingOnlyWithoutPiercing_IsSkipped()
    {
        // The shadow root's text falls inside "Save", so with shadow piercing, the default,
        // nothing holds the text, and the first call is broken. Options that cannot be read
        // may turn piercing off, and then the paragraph matches, so the second call is not
        // known to be broken.
        WriteSource("Shadow.cs", """
                    page.Locator("text=Save");
                    page.Locator("text=Save", options);
            """);
        var url = "data:text/html,<p>Sa<x-icon></x-icon>ve</p>"
            + "<script>document.querySelector('x-icon').attachShadow({mode:'open'}).textContent='ZZ'</script>";
        var jsonPath = Path.Combine(_workDir, "results.json");

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        await runner.RunAsync("*.cs", null, url, ci: true, jsonPath, CancellationToken.None);

        var results = JsonSerializer.Deserialize(
            await File.ReadAllTextAsync(jsonPath), CheckResultsJsonContext.Default.ListSelectorCheckResult)!;
        Assert.AreEqual(2, results.Count);
        Assert.AreEqual(SelectorCheckStatus.Broken, results.Single(r => r.SourceLine == 3).Status, stdout.ToString());
        Assert.AreEqual(SelectorCheckStatus.Skipped, results.Single(r => r.SourceLine == 4).Status, stdout.ToString());
    }

    [TestMethod]
    public async Task Run_ArgumentWithNoParameter_IsSkippedEvenWhenNothingMatches()
    {
        // The method has no parameter for the second argument, so what it does is unknown and
        // the call matching nothing without it proves nothing.
        WriteSource("Unbound.cs", "        page.GetByTestId(\"submit\", \"extra\");");
        var url = "data:text/html,<p>nothing</p>";

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", null, url, ci: true, null, CancellationToken.None);

        Assert.AreEqual(0, code, stdout.ToString());
        StringAssert.Contains(stdout.ToString(), "1 skipped", stdout.ToString());
        StringAssert.Contains(stdout.ToString(), "no parameter", stdout.ToString());
    }

    private static DomFingerprint PayButtonFingerprint()
    {
        var attributes = new Dictionary<string, string> { ["data-testid"] = "pay" };
        return new DomFingerprint(
            "button", attributes, "Pay", "html > body",
            DomFingerprintBuilder.ComputeHash("button", attributes, "Pay", "html > body"));
    }

    [TestMethod]
    public async Task Run_Fix_LeavesACallWithAnUnreadableArgumentAsWritten()
    {
        // The fingerprint finds the renamed button for both calls. A repair replaces the whole
        // call, so on the first it would drop the HasText the helper passes in: that call is
        // reported broken with no suggestion and left alone, while the second is repaired.
        WriteSource("Pay.cs", """
                    page.Locator("#old-pay", new() { HasText = label });
                    page.Locator("#old-checkout");
            """);
        var url = "data:text/html,<button data-testid='pay'>Pay</button>";
        var sourceFile = Path.Combine(_workDir, "Pay.cs");
        var manifest = new SelectorManifest(new[]
        {
            new SelectorEntry("#old-pay", "Locator", sourceFile, 3, url, PayButtonFingerprint()),
            new SelectorEntry("#old-checkout", "Locator", sourceFile, 4, url, PayButtonFingerprint()),
        });
        var manifestPath = Path.Combine(_workDir, "Pay.selectors.json");
        await SelectorManifestWriter.WriteAsync(manifest, manifestPath);
        var jsonPath = Path.Combine(_workDir, "results.json");

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync(
            "*.cs", manifestPath, baseUrl: null, ci: true, jsonPath,
            fix: true, backup: false, CancellationToken.None);

        Assert.AreEqual(1, code, stdout.ToString());
        var rewritten = await File.ReadAllTextAsync(sourceFile);
        StringAssert.Contains(rewritten, "page.Locator(\"#old-pay\", new() { HasText = label });", rewritten);
        Assert.IsFalse(rewritten.Contains("#old-checkout"), rewritten);
        var results = JsonSerializer.Deserialize(
            await File.ReadAllTextAsync(jsonPath), CheckResultsJsonContext.Default.ListSelectorCheckResult)!;
        Assert.AreEqual(SelectorCheckStatus.Broken, results[0].Status, stdout.ToString());
        Assert.IsNull(results[0].Suggestions, stdout.ToString());
        Assert.IsFalse(results[0].Fixed);
        StringAssert.Contains(results[0].Note, "no repair is suggested");
        Assert.IsTrue(results[1].Fixed, stdout.ToString());
    }

    [TestMethod]
    public async Task RunInteractive_CallWithUnreadableArgument_IsBrokenWithNothingToReview()
    {
        WriteSource("Pay.cs", "        page.Locator(\"#old-pay\", new() { HasText = label });");
        var url = "data:text/html,<button data-testid='pay'>Pay</button>";
        var sourceFile = Path.Combine(_workDir, "Pay.cs");
        var original = await File.ReadAllTextAsync(sourceFile);
        var manifest = new SelectorManifest(new[]
        {
            new SelectorEntry("#old-pay", "Locator", sourceFile, 3, url, PayButtonFingerprint()),
        });
        var manifestPath = Path.Combine(_workDir, "Pay.selectors.json");
        await SelectorManifestWriter.WriteAsync(manifest, manifestPath);

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunInteractiveAsync(
            "*.cs", manifestPath, ci: true, jsonOutputPath: null, backup: false, CancellationToken.None);

        Assert.AreEqual(1, code, stdout.ToString());
        StringAssert.Contains(stdout.ToString(), "nothing to review", stdout.ToString());
        StringAssert.Contains(stdout.ToString(), "1 broken", stdout.ToString());
        Assert.AreEqual(original, await File.ReadAllTextAsync(sourceFile));
    }

    [TestMethod]
    public async Task Run_FixThenRecheck_RepairedSelectorsAreHealthy()
    {
        // Each live element shares its text with a sibling, so a repair picks it out only
        // through its name or exact argument, and the next run has to check that argument.
        WriteSource("RoundTrip.cs", """
                    page.Locator("#old-save");
                    page.Locator("#old-draft");
            """);
        var url = "data:text/html,<button>Save</button><button>Save all</button><span>Draft</span><span>Draft copy</span>";
        var sourceFile = Path.Combine(_workDir, "RoundTrip.cs");

        static DomFingerprint Fingerprint(string tag, string text)
        {
            var attributes = new Dictionary<string, string>();
            return new DomFingerprint(
                tag, attributes, text, "html > body",
                DomFingerprintBuilder.ComputeHash(tag, attributes, text, "html > body"));
        }

        var manifest = new SelectorManifest(new[]
        {
            new SelectorEntry("#old-save", "Locator", sourceFile, 3, url, Fingerprint("button", "Save")),
            new SelectorEntry("#old-draft", "Locator", sourceFile, 4, url, Fingerprint("span", "Draft")),
        });
        var manifestPath = Path.Combine(_workDir, "RoundTrip.selectors.json");
        await SelectorManifestWriter.WriteAsync(manifest, manifestPath);

        var fixOutput = new StringWriter();
        var fixer = new CheckSelectorsRunner(fixOutput, new StringWriter(), useColor: false);
        var fixCode = await fixer.RunAsync(
            "*.cs", manifestPath, baseUrl: null, ci: true, jsonOutputPath: null,
            fix: true, backup: false, CancellationToken.None);

        Assert.AreEqual(0, fixCode, fixOutput.ToString());
        var rewritten = await File.ReadAllTextAsync(sourceFile);
        StringAssert.Contains(rewritten, "page.GetByRole(\"button\", name: \"Save\");", rewritten);
        StringAssert.Contains(rewritten, "page.GetByText(\"Draft\", exact: true);", rewritten);

        var jsonPath = Path.Combine(_workDir, "recheck.json");
        var recheckOutput = new StringWriter();
        var rechecker = new CheckSelectorsRunner(recheckOutput, new StringWriter(), useColor: false);
        var recheckCode = await rechecker.RunAsync(
            "*.cs", manifestPath: null, baseUrl: url, ci: true, jsonPath, CancellationToken.None);

        Assert.AreEqual(0, recheckCode, recheckOutput.ToString());
        var results = JsonSerializer.Deserialize(
            await File.ReadAllTextAsync(jsonPath), CheckResultsJsonContext.Default.ListSelectorCheckResult)!;
        Assert.AreEqual(2, results.Count);
        foreach (var r in results)
        {
            Assert.AreEqual(SelectorCheckStatus.Healthy, r.Status, recheckOutput.ToString());
            Assert.AreEqual(1, r.MatchCount, recheckOutput.ToString());
        }
    }

    [TestMethod]
    public async Task Run_JsonOutput_WritesDeserializableFile()
    {
        WriteSource("Json.cs", "        page.GetByTestId(\"submit\");");
        var url = "data:text/html,<button data-testid='submit'>Go</button>";
        var jsonPath = Path.Combine(_workDir, "results.json");

        var runner = new CheckSelectorsRunner(new StringWriter(), new StringWriter(), useColor: false);
        var code = await runner.RunAsync("*.cs", null, url, ci: false, jsonPath, CancellationToken.None);

        Assert.AreEqual(0, code);
        Assert.IsTrue(File.Exists(jsonPath));

        var content = await File.ReadAllTextAsync(jsonPath);
        var parsed = JsonSerializer.Deserialize(content, CheckResultsJsonContext.Default.ListSelectorCheckResult);

        Assert.IsNotNull(parsed);
        Assert.AreEqual(1, parsed!.Count);
        Assert.AreEqual(SelectorCheckStatus.Healthy, parsed[0].Status);
        Assert.AreEqual(1, parsed[0].MatchCount);
    }

    [TestMethod]
    public async Task Run_ManifestWithFingerprint_ProducesSuggestionForBrokenSelector()
    {
        // Source: test code references the old selector id.
        WriteSource("Fp.cs", "        page.GetByTestId(\"old-id\");");

        // HTML: button exists but with a different data-testid, matching the
        // fingerprint's key attributes.
        var url = "data:text/html,<button data-testid='new-id'>Go</button>";

        // Build a manifest entry whose fingerprint describes the live button.
        // The hash is computed canonically so the strict path catches it;
        // the attribute-match fallback is also sufficient if outerHTML differs.
        var fingerprint = new DomFingerprint(
            TagName: "button",
            KeyAttributes: new Dictionary<string, string> { ["data-testid"] = "new-id" },
            VisibleText: "Go",
            AncestorPath: "html > body",
            Hash: DomFingerprintBuilder.ComputeHash(
                "button",
                new Dictionary<string, string> { ["data-testid"] = "new-id" },
                "Go",
                "html > body"));

        var manifest = new SelectorManifest(new[]
        {
            new SelectorEntry(
                Selector: "old-id",
                LocatorMethod: "GetByTestId",
                SourceFile: Path.Combine(_workDir, "Fp.cs"),
                SourceLine: 3,
                PageUrl: url,
                Fingerprint: fingerprint),
        });

        var manifestPath = Path.Combine(_workDir, "Fp.selectors.json");
        await SelectorManifestWriter.WriteAsync(manifest, manifestPath);

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync("*.cs", manifestPath, baseUrl: null, ci: false, null, CancellationToken.None);

        Assert.AreEqual(0, code);
        var output = stdout.ToString();
        StringAssert.Contains(output, "BROKEN");
        StringAssert.Contains(output, "GetByTestId(\"new-id\")");
        StringAssert.Contains(output, "(High,",
            "Ranked suggestion should be annotated with its confidence level");
    }

    [TestMethod]
    public async Task Run_Fix_RewritesSourceAndBacksUp()
    {
        WriteSource("Fix.cs", "        page.GetByTestId(\"old-id\");");
        var url = "data:text/html,<button data-testid='new-id'>Go</button>";

        var fingerprint = new DomFingerprint(
            TagName: "button",
            KeyAttributes: new Dictionary<string, string> { ["data-testid"] = "new-id" },
            VisibleText: "Go",
            AncestorPath: "html > body",
            Hash: DomFingerprintBuilder.ComputeHash(
                "button",
                new Dictionary<string, string> { ["data-testid"] = "new-id" },
                "Go",
                "html > body"));
        var sourceFile = Path.Combine(_workDir, "Fix.cs");
        var manifest = new SelectorManifest(new[]
        {
            new SelectorEntry("old-id", "GetByTestId", sourceFile, 3, url, fingerprint),
        });
        var manifestPath = Path.Combine(_workDir, "Fix.selectors.json");
        await SelectorManifestWriter.WriteAsync(manifest, manifestPath);

        var stdout = new StringWriter();
        var runner = new CheckSelectorsRunner(stdout, new StringWriter(), useColor: false);

        var code = await runner.RunAsync(
            glob: "*.cs",
            manifestPath: manifestPath,
            baseUrl: null,
            ci: true,
            jsonOutputPath: null,
            fix: true,
            backup: true,
            CancellationToken.None);

        Assert.AreEqual(0, code, "Fixed selectors should not trigger a --ci failure");
        var rewritten = await File.ReadAllTextAsync(sourceFile);
        StringAssert.Contains(rewritten, "GetByTestId(\"new-id\")");
        Assert.IsFalse(rewritten.Contains("\"old-id\""));
        Assert.IsTrue(File.Exists(sourceFile + ".bak"));
        StringAssert.Contains(stdout.ToString(), "Fixed 1 of 1 broken selectors in 1 files");
    }

    [TestMethod]
    public async Task Run_Fix_NoBackup_SuppressesBakFile()
    {
        WriteSource("NoBak.cs", "        page.GetByTestId(\"old-id\");");
        var url = "data:text/html,<button data-testid='new-id'>Go</button>";

        var fingerprint = new DomFingerprint(
            "button",
            new Dictionary<string, string> { ["data-testid"] = "new-id" },
            "Go",
            "html > body",
            DomFingerprintBuilder.ComputeHash(
                "button",
                new Dictionary<string, string> { ["data-testid"] = "new-id" },
                "Go",
                "html > body"));
        var sourceFile = Path.Combine(_workDir, "NoBak.cs");
        var manifest = new SelectorManifest(new[]
        {
            new SelectorEntry("old-id", "GetByTestId", sourceFile, 3, url, fingerprint),
        });
        var manifestPath = Path.Combine(_workDir, "NoBak.selectors.json");
        await SelectorManifestWriter.WriteAsync(manifest, manifestPath);

        var runner = new CheckSelectorsRunner(new StringWriter(), new StringWriter(), useColor: false);
        await runner.RunAsync("*.cs", manifestPath, null, ci: false, null, fix: true, backup: false, CancellationToken.None);

        Assert.IsFalse(File.Exists(sourceFile + ".bak"));
        StringAssert.Contains(await File.ReadAllTextAsync(sourceFile), "new-id");
    }
}
