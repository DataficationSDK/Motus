using Motus.Cli.Services;

namespace Motus.Cli.Tests.Services;

[TestClass]
public class SelectorParserTests
{
    private const string SourceFile = "/tmp/Sample.cs";

    [TestMethod]
    public void ParseSource_LocatorWithStringLiteral_ExtractsSelector()
    {
        const string source = """
            class T {
                void M() {
                    page.Locator("#submit");
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(1, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
        var sel = result.Selectors[0];
        Assert.AreEqual("#submit", sel.Selector);
        Assert.AreEqual("Locator", sel.LocatorMethod);
        Assert.AreEqual(SourceFile, sel.SourceFile);
        Assert.AreEqual(3, sel.SourceLine);
        Assert.IsFalse(sel.IsInterpolated);
    }

    [TestMethod]
    public void ParseSource_AllLocatorMethods_ExtractsEachMethod()
    {
        const string source = """
            class T {
                void M() {
                    page.Locator("#a");
                    page.GetByRole(AriaRole.Button);
                    page.GetByText("Sign in");
                    page.GetByTestId("submit");
                    page.GetByLabel("Email");
                    page.GetByPlaceholder("you@example.com");
                    page.GetByAltText("Logo");
                    page.GetByTitle("Help");
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(8, result.Selectors.Count, "expected one entry per locator method");
        Assert.AreEqual(0, result.Warnings.Count);

        var byMethod = result.Selectors.ToDictionary(s => s.LocatorMethod);
        Assert.AreEqual("#a", byMethod["Locator"].Selector);
        Assert.AreEqual("AriaRole.Button", byMethod["GetByRole"].Selector);
        Assert.AreEqual("Sign in", byMethod["GetByText"].Selector);
        Assert.AreEqual("submit", byMethod["GetByTestId"].Selector);
        Assert.AreEqual("Email", byMethod["GetByLabel"].Selector);
        Assert.AreEqual("you@example.com", byMethod["GetByPlaceholder"].Selector);
        Assert.AreEqual("Logo", byMethod["GetByAltText"].Selector);
        Assert.AreEqual("Help", byMethod["GetByTitle"].Selector);

        Assert.AreEqual(3, byMethod["Locator"].SourceLine);
        Assert.AreEqual(10, byMethod["GetByTitle"].SourceLine);
    }

    [TestMethod]
    public void ParseSource_NameofArgument_ExtractsIdentifierValue()
    {
        const string source = """
            class T {
                void M() {
                    page.GetByTestId(nameof(LoginForm));
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(1, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
        Assert.AreEqual("LoginForm", result.Selectors[0].Selector);
        Assert.AreEqual("GetByTestId", result.Selectors[0].LocatorMethod);
        Assert.IsFalse(result.Selectors[0].IsInterpolated);
    }

    [TestMethod]
    public void ParseSource_NameofWithMemberAccess_ExtractsLastSegment()
    {
        const string source = """
            class T {
                void M() {
                    page.GetByTestId(nameof(Forms.Login));
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(1, result.Selectors.Count);
        Assert.AreEqual("Login", result.Selectors[0].Selector);
    }

    [TestMethod]
    public void ParseSource_GetByRoleWithEnum_RecordsRoleExpression()
    {
        const string source = """
            class T {
                void M() {
                    page.GetByRole(AriaRole.Button);
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(1, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
        Assert.AreEqual("AriaRole.Button", result.Selectors[0].Selector);
        Assert.AreEqual("GetByRole", result.Selectors[0].LocatorMethod);
        Assert.IsFalse(result.Selectors[0].IsInterpolated);
    }

    [TestMethod]
    public void ParseSource_InterpolatedString_FlagsInterpolated()
    {
        const string source = """
            class T {
                void M() {
                    var id = 42;
                    page.Locator($"#user-{id}");
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(1, result.Selectors.Count);
        Assert.AreEqual(1, result.Warnings.Count);
        Assert.IsTrue(result.Selectors[0].IsInterpolated);
        Assert.AreEqual("#user-{…}", result.Selectors[0].Selector);
        Assert.AreEqual(4, result.Warnings[0].SourceLine);
        StringAssert.Contains(result.Warnings[0].Message, "interpolated string");
    }

    [TestMethod]
    public void ParseSource_NonLocatorMethodCalls_Ignored()
    {
        const string source = """
            class T {
                void M() {
                    Console.WriteLine("hello");
                    other.SomeMethod("foo");
                    helper.Click();
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(0, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public void ParseSource_DynamicArgument_EmitsWarningAndSkips()
    {
        const string source = """
            class T {
                void M() {
                    var sel = "#submit";
                    page.Locator(sel);
                    page.Locator("#a" + "#b");
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(0, result.Selectors.Count);
        Assert.AreEqual(2, result.Warnings.Count);
        StringAssert.Contains(result.Warnings[0].Message, "not a static expression");
    }

    [TestMethod]
    public void ParseSource_MultipleSelectorsInOneFile_ReportsCorrectLineNumbers()
    {
        const string source = """
            class T {
                void M() {
                    page.Locator("#a");
                    page.Locator("#b");

                    page.Locator("#c");
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(3, result.Selectors.Count);
        Assert.AreEqual(3, result.Selectors[0].SourceLine);
        Assert.AreEqual(4, result.Selectors[1].SourceLine);
        Assert.AreEqual(6, result.Selectors[2].SourceLine);
    }

    [TestMethod]
    public void ParseSource_EmptyArgumentList_DoesNotThrow()
    {
        // .Locator() with no args is invalid C#, but Roslyn parses it anyway.
        // The parser must not crash; it should silently skip.
        const string source = """
            class T {
                void M() {
                    page.Locator();
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(0, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public void ParseSource_GetByRoleName_ReadInEveryArgumentForm()
    {
        const string source = """
            class T {
                void M() {
                    page.GetByRole("button", name: "Save");
                    page.GetByRole("button", "Save");
                    page.GetByRole(name: "Save", role: "button");
                    page.GetByRole(AriaRole.Button, name: nameof(Save));
                    page.GetByRole("button", name: null);
                    page.GetByRole("button");
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(6, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
        for (var i = 0; i < 4; i++)
        {
            var sel = result.Selectors[i];
            Assert.AreEqual("Save", sel.Name, $"line {sel.SourceLine}");
            Assert.IsNull(sel.SkipReason, $"line {sel.SourceLine}");
        }
        Assert.AreEqual("button", result.Selectors[2].Selector,
            "a named role argument written second is still the role");
        Assert.AreEqual("AriaRole.Button", result.Selectors[3].Selector);
        Assert.IsNull(result.Selectors[4].Name);
        Assert.AreEqual("name: null", result.Selectors[4].Arguments);
        Assert.IsNull(result.Selectors[5].Name);
        Assert.IsNull(result.Selectors[5].Arguments);
    }

    [TestMethod]
    public void ParseSource_ExactArgument_ReadForEveryTextMethod()
    {
        const string source = """
            class T {
                void M() {
                    page.GetByText("Save", exact: true);
                    page.GetByLabel("Email", true);
                    page.GetByPlaceholder(exact: true, text: "you@example.com");
                    page.GetByTitle("Help", exact: false);
                    page.GetByAltText("Logo", exact: null);
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(5, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
        Assert.AreEqual(true, result.Selectors[0].Exact);
        Assert.AreEqual(true, result.Selectors[1].Exact);
        Assert.AreEqual(true, result.Selectors[2].Exact);
        Assert.AreEqual("you@example.com", result.Selectors[2].Selector);
        Assert.AreEqual(false, result.Selectors[3].Exact);
        Assert.IsNull(result.Selectors[4].Exact);
        Assert.IsTrue(result.Selectors.All(s => s.SkipReason is null));
    }

    [TestMethod]
    public void ParseSource_LocatorOptions_ReadsWhatChangesTheMatch()
    {
        const string source = """
            class T {
                void M() {
                    page.Locator("li", new LocatorOptions { HasText = "Save" });
                    page.Locator("li", new() { HasText = "Save", PierceShadow = false, Timeout = 500 });
                    page.Locator("li", options: new Motus.Abstractions.LocatorOptions { Timeout = 500 });
                    page.Locator("li", null);
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(4, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
        Assert.AreEqual("Save", result.Selectors[0].Options?.HasText);
        Assert.IsNull(result.Selectors[0].Options?.PierceShadow);
        Assert.AreEqual("Save", result.Selectors[1].Options?.HasText);
        Assert.AreEqual(false, result.Selectors[1].Options?.PierceShadow);
        Assert.IsNull(result.Selectors[2].Options, "a timeout does not change what the locator matches");
        Assert.IsNull(result.Selectors[3].Options);
        Assert.IsTrue(result.Selectors.All(s => s.SkipReason is null));
    }

    [TestMethod]
    public void ParseSource_LaterArgumentNotStatic_SkipsTheCallWithAWarning()
    {
        const string source = """
            class T {
                void M(string label, bool exact, LocatorOptions options) {
                    page.GetByRole("button", name: label);
                    page.GetByRole("button", name: $"Save {label}");
                    page.GetByText("Save", exact: exact);
                    page.Locator("li", options);
                    page.Locator("li", new LocatorOptions { Has = inner });
                    page.Locator("li", new LocatorOptions { HasText = label });
                    page.GetByRole(AriaRole.Button, new() { Name = "Save" });
                    page.GetByTestId("submit", "extra");
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(8, result.Selectors.Count);
        Assert.AreEqual(8, result.Warnings.Count);
        foreach (var sel in result.Selectors)
        {
            Assert.IsNotNull(sel.SkipReason, $"line {sel.SourceLine} should be skipped");
            Assert.IsFalse(sel.IsInterpolated);
        }
        StringAssert.Contains(result.Selectors[0].SkipReason, "'name'");
        StringAssert.Contains(result.Selectors[2].SkipReason, "'exact'");
        StringAssert.Contains(result.Selectors[3].SkipReason, "'options'");
        StringAssert.Contains(result.Selectors[4].SkipReason, "'Has'");
        StringAssert.Contains(result.Selectors[5].SkipReason, "'HasText'");
        StringAssert.Contains(result.Selectors[7].SkipReason, "no parameter");
        Assert.AreEqual("name: label", result.Selectors[0].Arguments);

        // A name, an exact or an options object can only narrow the call, so it is checked
        // without them for a broken verdict. An argument with no parameter could mean anything.
        for (var i = 0; i < 7; i++)
            Assert.IsTrue(result.Selectors[i].CheckWithoutLaterArguments, $"line {result.Selectors[i].SourceLine}");
        Assert.IsFalse(result.Selectors[7].CheckWithoutLaterArguments);
        StringAssert.Contains(result.Warnings[0].Message, "reported broken if it then matches nothing");
        StringAssert.Contains(result.Warnings[7].Message, "the call was skipped");
    }

    [TestMethod]
    public void ParseSource_RepairSuggestionForms_ReadBackWithTheirArguments()
    {
        // --fix writes the top suggestion into the source, so the next run has to read every
        // argument of what it wrote, or a repaired selector is checked as a broader one.
        var suggestions = new[]
        {
            RepairSuggestionPipeline.TranslateToLocatorCall("role", "role=button[name=\"Save\"]"),
            RepairSuggestionPipeline.TranslateToLocatorCall("text", "text=\"Save\""),
            SuggestionBuilder.Build(new FingerprintCandidate(
                "div", new Dictionary<string, string> { ["role"] = "tab" }, "Save", "html > body")),
        };
        Assert.AreEqual("GetByRole(\"button\", name: \"Save\")", suggestions[0]);
        Assert.AreEqual("GetByText(\"Save\", exact: true)", suggestions[1]);
        Assert.AreEqual("GetByRole(\"tab\", name: \"Save\")", suggestions[2]);

        var source = $$"""
            class T {
                void M() {
                    page.{{suggestions[0]}};
                    page.{{suggestions[1]}};
                    page.{{suggestions[2]}};
                }
            }
            """;

        var result = SelectorParser.ParseSource(source, SourceFile);

        Assert.AreEqual(3, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
        Assert.AreEqual("Save", result.Selectors[0].Name);
        Assert.AreEqual(true, result.Selectors[1].Exact);
        Assert.AreEqual("Save", result.Selectors[2].Name);
    }

    [TestMethod]
    public async Task ParseGlobAsync_ResolvesGlobAndAggregates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"motus-parser-test-{Guid.NewGuid():N}");
        var nestedDir = Path.Combine(tempDir, "nested");
        Directory.CreateDirectory(nestedDir);

        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "A.cs"),
                """
                class A { void M() { page.Locator("#a"); } }
                """);
            await File.WriteAllTextAsync(
                Path.Combine(nestedDir, "B.cs"),
                """
                class B { void M() { page.GetByText("hello"); } }
                """);
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Notes.txt"),
                "page.Locator(\"#ignored\")");

            var result = await SelectorParser.ParseGlobAsync("**/*.cs", tempDir);

            Assert.AreEqual(2, result.Selectors.Count);
            var selectorValues = result.Selectors.Select(s => s.Selector).OrderBy(s => s).ToArray();
            CollectionAssert.AreEqual(new[] { "#a", "hello" }, selectorValues);

            foreach (var sel in result.Selectors)
                Assert.IsTrue(Path.IsPathRooted(sel.SourceFile), "SourceFile should be absolute");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task ParseGlobAsync_NoMatches_ReturnsEmpty()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"motus-parser-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var result = await SelectorParser.ParseGlobAsync("**/*.cs", tempDir);

            Assert.AreEqual(0, result.Selectors.Count);
            Assert.AreEqual(0, result.Warnings.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task ParseGlobAsync_NonexistentBaseDirectory_ReturnsEmpty()
    {
        var bogus = Path.Combine(Path.GetTempPath(), $"motus-parser-missing-{Guid.NewGuid():N}");

        var result = await SelectorParser.ParseGlobAsync("**/*.cs", bogus);

        Assert.AreEqual(0, result.Selectors.Count);
        Assert.AreEqual(0, result.Warnings.Count);
    }
}
