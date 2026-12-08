# CLI Reference

Every command the `motus` tool exposes, with its arguments, options and defaults.

```bash
dotnet tool install -g Motus.Cli
motus --help
```

The tool targets .NET 10 or later. Most commands need a browser, which `motus install` provides.

| Command | Purpose |
|---|---|
| [`motus run`](#motus-run) | Discover and execute tests from compiled assemblies |
| [`motus record`](#motus-record) | Record browser interactions and emit test code |
| [`motus codegen`](#motus-codegen) | Generate Page Object Model classes from live pages |
| [`motus install`](#motus-install) | Download and install a browser |
| [`motus screenshot`](#motus-screenshot) | Capture a screenshot of a page |
| [`motus pdf`](#motus-pdf) | Render a page to PDF |
| [`motus trace show`](#motus-trace-show) | Open a recorded trace in the viewer |
| [`motus trx show`](#motus-trx-show) | Open a TRX result file in the viewer |
| [`motus shard merge`](#motus-shard-merge) | Merge per-shard result files into one report |
| [`motus check-selectors`](#motus-check-selectors) | Validate recorded selectors against live pages |
| [`motus mcp`](#motus-mcp) | Run the MCP server for agent clients |
| [`motus update-protocol`](#motus-update-protocol) | Refresh the bundled CDP protocol definitions |

---

## `motus run`

Discovers tests in compiled assemblies and executes them.

```bash
# Run everything in an assembly
motus run bin/Release/net10.0/MyTests.dll

# Filter by name, and use four workers
motus run bin/Release/net10.0/MyTests.dll --filter Checkout --workers 4

# Write a JUnit file for CI as well as the console table
motus run bin/Release/net10.0/MyTests.dll --reporter console --reporter junit:results.xml

# One shard of four, retrying a test whose browser, page or frame closed up to twice
motus run bin/Release/net10.0/MyTests.dll --shard 1/4 --retries 2
```

| Option | Default | Description |
|---|---|---|
| `[assemblies]` | none | One or more test assembly paths. |
| `--filter` | none | Keep only tests whose fully qualified name contains this substring. Case-insensitive. |
| `--reporter` | `console` | Output format: `console`, `junit:<path>`, `html:<path>`, `trx:<path>`. Repeat for more than one. Without it, the `reporter` section of `motus.config.json` chooses, then the console. |
| `--workers` | `auto` | Parallel workers. `auto` uses the processor count. |
| `--visual` | `false` | Launch the visual runner on port 5100 instead of running in the terminal. The visual runner does not apply accessibility enforcement or show violations, whatever `--a11y` says; a terminal run does. |
| `--a11y` | none | Accessibility audits for the run: `off` switches them off, `warn` reports violations, `enforce` also fails tests with error-severity violations, and with warning-severity ones unless `accessibility.includeWarnings` is `false`. Outranks `accessibility.mode` in `motus.config.json`; options set in code outrank it. Any other value stops the run with exit code `1`. |
| `--perf-budget` | `false` | Enforce the performance budget from configuration. |
| `--coverage` | none | Collect coverage and report it: `console`, `html:<dir>`, `cobertura:<path>`. Repeat for more than one. |
| `--retries` | `flaky.retries`, else `0` | Extra attempts for a failing test. |
| `--retry-policy` | `flaky.retryPolicy`, else `transient` | Which failures `--retries` re-runs: `transient` for a test whose browser, page or frame closed under it, `flake` for any failure. |
| `--fail-on-flaky` | `flaky.failOnFlaky`, else `false` | Exit non-zero when any test is flaky. By default a flaky test passes with a warning. |
| `--quarantine` | `flaky.quarantinePath`, else none | Path to a quarantine list file. Listed tests run and report but do not gate the run. |
| `--flaky-history` | `flaky.historyPath`, else none | Path to a JSON file accumulating per-test run, failure and flaky-pass counts. |
| `--shard` | `shard.index` and `shard.total`, else none | Run one shard: `<index>/<total>`, 1-based, for example `1/4`. |

The retry, flake and shard options fall back to the `flaky` and `shard` settings in `motus.config.json` or their `MOTUS_*` environment variables when they are not given. `motus run --help` prints `-1` as the default of `--retries`, which stands for "not given".

The output path for a reporter is part of its value, so it is `--reporter junit:results.xml` rather than a separate flag. A value that names no reporter, `--reporter junit` with no path among them, stops the run with an error before any test starts.

**Where tests run.** Each test assembly runs in a test host process of its own, the way `dotnet test` runs it. The process is started with the assembly's own `.deps.json` and `.runtimeconfig.json`, so the tests get the versions of their dependencies that they were built with (an app that uses SkiaSharp 3 gets SkiaSharp 3, whatever `motus` itself uses), and the ASP.NET Core and other frameworks they reference. Both `AppContext.BaseDirectory` and the current directory are the assembly's output folder, which is what `WebApplicationFactory` and anything else that reads files beside the tests expects:

- A relative path a test uses, including a relative `failure.tracePath` or `failure.screenshotPath`, resolves against the output folder, as it does under `dotnet test`.
- `motus.config.json` is still looked up from the directory `motus run` was started in, so the runner and its test hosts read the same settings.
- The tests run on the Motus version their project references. When that differs from the version of `motus`, `motus run` prints a warning; keep the two on the same version. With an older Motus, anything that version cannot provide, such as accessibility reports, performance metrics or coverage, is left out with a warning, and the tests still run and report their results.
- A suite built for an older .NET than `motus` runs on the newest .NET installed.
- A test that ends its process, or crashes it, takes only its test host down: that test fails with the host's exit code, each test of that assembly still to run fails saying it did not run, and other assemblies carry on. Whatever the process wrote before it ended, such as a stack overflow report, is on the console.
- Starting a test host adds a fraction of a second per assembly. The visual runner starts a new one for each run, so a rebuilt assembly is picked up by the next run without restarting the runner. It finds each test again by its class, method and, for a data row, its place in its data source, so a row whose name changes on every read (one that carries a Guid or a time) still runs; a row its data source no longer returns fails saying so.

**How tests run.** Inside the test host, the runners call the tests by reflection, without going through the MSTest, NUnit or xUnit test adapter. They cover the parts of each framework that suites lean on:

- MSTest tests get a `TestContext`, through their `TestContext` property or a constructor that takes one, and `[AssemblyInitialize]`, `[ClassInitialize]` and the matching cleanup methods receive one when they take it. It carries `TestName`, `FullyQualifiedTestClassName` and a `CancellationTokenSource`, and `CurrentTestOutcome` is the test's own outcome by the time `[TestCleanup]` runs. `WriteLine` goes to the console. Files passed to `AddResultFile` are left where they are rather than attached to a result.
- `[DataRow]`, `[DynamicData]` and any other MSTest data source run as one test per row, named the way MSTest names them, such as `SignInTests.SignsIn (owner)`. `--filter` matches that name, so it can select a single row.
- Setup methods (`[TestInitialize]`, NUnit `[SetUp]`) run base class first. Cleanup methods (`[TestCleanup]`, NUnit `[TearDown]`) run derived class first and base class last, and each one runs even when an earlier one throws. A cleanup method, or the test instance's `Dispose`, that throws fails the test, as MSTest, NUnit and xUnit do, with a message that names the cleanup; when the test had already failed or skipped, its own message comes first.
- A test that ends itself with `Assert.Inconclusive`, `Assert.Ignore` or an NUnit assumption that does not hold (`Assume.That`) is skipped, with its message as the reason, and NUnit's `Assert.Pass` passes the test. A skipped test is counted under skipped in the summary and the reports, is never retried, and does not change the exit code, even when it is quarantined.
- `[ClassInitialize]` and NUnit's `[OneTimeSetUp]` run once for their class. When one throws, each test of the class fails with its exception without running; when one ends with `Assert.Inconclusive` or `Assert.Ignore`, each test of the class is skipped.
- NUnit fixtures run as NUnit runs them by default: one instance for all the tests of the fixture, with its `[OneTimeSetUp]` methods, static or not, run base class first before its first test, and its `[OneTimeTearDown]` methods derived class first, then `Dispose`, after its last. A failing `[OneTimeSetUp]` fails each test of the fixture, and the teardown still runs. `[TestFixture]` is optional, as in NUnit. A fixture marked `[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]` gets an instance per test, and its one-time methods are static. NUnit's `TestContext.CurrentContext` names the running test, and in `[TearDown]` its `Result.Outcome` is the test's own outcome.
- xUnit test classes run as xUnit 2 runs them: a new instance for each test, built through the class's only public constructor, which can take its class fixtures (`IClassFixture<T>`), the fixtures of its collection (`ICollectionFixture<T>` on the `[CollectionDefinition]` that its `[Collection]` names, declared in the test assembly) and an `ITestOutputHelper`, whose output goes to the console. A class fixture can take its collection's fixtures. `IAsyncLifetime` and `IDisposable` run on the test class and on each fixture. A class whose constructor takes anything else fails each of its tests with a message that names the parameter, and a fixture that fails to build fails each test that needs it. `[Fact(Skip = ...)]` is ignored.
- The tests that share an NUnit fixture instance, or an xUnit collection and its fixtures, never run at the same time, whatever `--workers` and `[Parallelizable]` say. Tests of other fixtures and collections still run side by side. An NUnit fixture is torn down, and xUnit fixtures are disposed, after the last test of their class or collection in the run.
- Attributes derived from `[TestClass]` or `[TestMethod]`, such as `[DataTestMethod]`, `[MotusTestClass]` and `[MotusTestMethod]`, mark tests as the attributes they derive from do. NUnit `[TestCase]` and xUnit `[Theory]` tests are not run. xUnit v3 and assembly-level `[CollectionBehavior]` settings are not supported; run those suites with `dotnet test`.

**Exit code.** `0` when every test that ran passed or was skipped. `1` when any test failed, when a test assembly could not be loaded or its test host could not start, when an assembly holds no test that `motus run` can run, when `--filter` matches no test in any assembly, when a coverage threshold was missed, or when `--fail-on-flaky` was given and any test was flaky. The tests of the other assemblies still run. A shard left with no tests by `--shard` is not a failure.

See [Sharding](../guides/sharding.md), [Flaky Tests and Quarantine](../guides/flaky-tests-and-quarantine.md), and [Configuration](../guides/configuration.md) for the settings behind these.

---

## `motus record`

Launches a headed browser, records what you do, and writes it out as test code.

```bash
motus record --url https://example.com --output LoginTest.cs
motus record --connect ws://localhost:9222 --framework xunit
```

| Option | Default | Description |
|---|---|---|
| `--url` | none | Starting URL to navigate to. |
| `--output` | `recorded-test.cs` | Output file path for the generated code. |
| `--framework` | `mstest` | Target framework: `mstest`, `xunit`, `nunit`. |
| `--connect` | none | WebSocket endpoint of an already-running browser. |
| `--class-name` | `RecordedTest` | Generated class name. |
| `--method-name` | `RecordedScenario` | Generated method name. |
| `--namespace` | `Motus.Generated` | Generated namespace. |
| `--preserve-timing` | `false` | Emit delays between actions matching the original pace. |
| `--width` | `1024` | Viewport width in pixels. |
| `--height` | `768` | Viewport height in pixels. |
| `--selector-priority` | none | Comma-separated strategy order, for example `data-testid,role,text,css`. A name that matches no strategy stops the recording before it starts. |

Without `--output`, `--framework` or `--selector-priority`, the values come from the `recorder` section of `motus.config.json`. The framework is checked before the browser opens.

---

## `motus codegen`

Crawls a page and generates Page Object Model classes from what it finds.

```bash
# Straight from a URL
motus codegen https://example.com/login --output ./Pages --namespace MyApp.Pages

# Open a browser, navigate and sign in yourself, then press Enter to analyze
motus codegen --headed --output ./Pages

# Only look inside a dialog
motus codegen https://example.com/login --scope "#login-form" --output ./Pages
```

| Option | Default | Description |
|---|---|---|
| `[url]` | none | One or more URLs. Optional when `--headed` or `--connect` is used. |
| `--output` | `.` | Output directory for generated files. |
| `--namespace` | `Motus.Generated` | Namespace for generated classes. |
| `--headed` | `false` | Launch a visible browser so you can navigate before analysis. |
| `--connect` | none | WebSocket endpoint of an already-running browser, for example `ws://localhost:9222`. |
| `--scope` | none | CSS selector limiting discovery to one container, for example `".modal-dialog"`. |
| `--selector-priority` | none | Comma-separated strategy order, for example `testid,role,text,css`. |
| `--timeout` | `30000` | Navigation timeout in milliseconds. |
| `--detect-listeners` | `false` | Also treat elements carrying JavaScript event listeners as interesting. |

---

## `motus install`

Downloads a browser into the local cache.

```bash
motus install
motus install --revision 149.0.7827.156
motus install --channel firefox
```

| Option | Default | Description |
|---|---|---|
| `--channel` | `chromium` | Browser to install: `chromium`, `chrome`, `edge`, `firefox`. See below for what each one does. |
| `--revision` | current stable | Chrome for Testing version to download, for example `149.0.7827.156`, instead of the current stable one. Applies to `chromium` only. |
| `--path` | default cache | Override the browser cache directory. |

What the command does depends on the channel:

- `chromium` downloads a Chrome for Testing build into the cache.
- `firefox` downloads and installs Firefox into the cache on Windows. On macOS and Linux it downloads nothing and prints how to install Firefox with the system package manager.
- `chrome` and `edge` are not downloaded. The command prints that they should be installed system-wide, and they must already be on the machine.

The command exits `0` for each of these, including the cases that install nothing.

Pinning a revision is what makes a CI run reproducible when the stable channel moves. A launch that names no browser, or names `chromium`, uses the browser installed into the default cache, ahead of one installed on the machine. A fresh download prints the path of the browser executable, which is the value to hand to `launch.executablePath` or `MOTUS_EXECUTABLE_PATH` to name it explicitly, and which a download made with `--path` needs. When that version is already in the cache, the command prints its directory instead; the executable's path is in the `.installed.chromium` file in the cache directory (`~/.motus/browsers` by default). See [Browser Lifecycle](../architecture/browser-lifecycle.md).

---

## `motus screenshot`

Captures a page to an image.

```bash
motus screenshot https://example.com --output page.png
motus screenshot https://example.com --output page.png --full-page --width 1920 --height 1080
motus screenshot https://example.com --output page.png --delay 5 --hide-banners
```

| Option | Default | Description |
|---|---|---|
| `[url]` | none | URL to capture. |
| `--output` | `screenshot.png` | Output file path. |
| `--full-page` | `false` | Capture the whole scrollable page rather than the viewport. |
| `--width` | `1280` | Viewport width in pixels. |
| `--height` | `720` | Viewport height in pixels. |
| `--timeout` | `60` | Navigation timeout in seconds. |
| `--wait-until` | `Load` | Wait condition: `Load`, `DOMContentLoaded`, `NetworkIdle`. |
| `--delay` | `0` | Seconds to wait after navigation before capturing. |
| `--hide-banners` | `false` | Remove cookie consent and privacy banners first. |

---

## `motus pdf`

Renders a page to PDF.

```bash
motus pdf https://example.com --output page.pdf
motus pdf https://example.com --output page.pdf --delay 5 --hide-banners --width 1440
```

| Option | Default | Description |
|---|---|---|
| `[url]` | none | URL to render. |
| `--output` | `output.pdf` | Output file path. |
| `--timeout` | `60` | Navigation timeout in seconds. |
| `--wait-until` | `Load` | Wait condition: `Load`, `DOMContentLoaded`, `NetworkIdle`. |
| `--width` | `1440` | Viewport width in pixels. |
| `--delay` | `0` | Seconds to wait after navigation before rendering. |
| `--hide-banners` | `false` | Remove cookie consent and privacy banners first. |

---

## `motus trace show`

Opens a trace ZIP in the visual runner, showing a timeline of events with screenshots and network activity.

```bash
motus trace show trace.zip --port 5200
```

| Option | Default | Description |
|---|---|---|
| `[file]` | none | Path to a trace ZIP file. |
| `--port` | `5200` | Port for the viewer. |

---

## `motus trx show`

Opens a TRX result file in the visual runner.

```bash
motus trx show results.trx --port 5300
```

| Option | Default | Description |
|---|---|---|
| `[file]` | none | Path to a `.trx` result file. |
| `--port` | `5300` | Port for the viewer. |

The path must exist and end in `.trx`.

---

## `motus shard merge`

Reads the result files written by each shard and combines them into one report.

```bash
motus shard merge results.shard-*.xml --output junit:results.xml --expect 4
```

| Option | Default | Description |
|---|---|---|
| `[files]` | none | One or more per-shard result files, JUnit or TRX. A glob is accepted if the shell did not expand it. |
| `--output` | none | Write the merged report: `junit:<path>` or `trx:<path>`. Repeat for more than one. Omit for a console summary only. |
| `--expect` | none | Assert that exactly this many shards are present, read from the coordinates each shard stamped into its file. |

**Use `--expect` in CI.** Without it, a shard whose agent died before writing its file is simply absent, and the merge reports a smaller, entirely green suite. That failure is invisible precisely when it matters. See [Sharding](../guides/sharding.md).

**Exit code.** `0` when every shard was present, the merge validated, and no test failed. `1` otherwise.

---

## `motus check-selectors`

Scans C# sources for recorded selectors and checks each one against a live page.

```bash
motus check-selectors "./Tests/**/*.cs" --base-url https://staging.example.com --ci
motus check-selectors "./Tests/**/*.cs" --manifest Login.selectors.json --fix
```

| Option | Default | Description |
|---|---|---|
| `[glob]` | none | Glob for the C# files to scan, for example `"./Tests/**/*.cs"`. |
| `--manifest` | none | Path to a `*.selectors.json` manifest. Selectors are then checked against the page URL each was recorded on. |
| `--base-url` | none | Check every selector against this one URL. Required when `--manifest` is not given. |
| `--ci` | `false` | Exit non-zero if any selector is broken. |
| `--json` | none | Write full results as JSON to this path. |
| `--fix` | `false` | Apply high-confidence repairs to the source files. |
| `--no-backup` | `false` | Skip writing `.bak` files when applying repairs. |
| `--interactive` | `false` | Review and apply repairs one selector at a time in the visual runner. |

A selector that matches exactly one element is healthy, one that matches none is broken, and one that matches several is ambiguous. Each call is checked with every argument that narrows what it matches, passed by name or by position: the `name` of `GetByRole`, the `exact` of `GetByText`, `GetByLabel`, `GetByPlaceholder`, `GetByTitle` and `GetByAltText`, and the `HasText` and `PierceShadow` options of `Locator`. A call whose later arguments cannot be read from the source, such as a variable, an interpolated string or a `Has` locator, gets a warning and is checked with its first argument alone. Those arguments can only narrow what the call matches, so when that check matches nothing, the call as written matches nothing too: it is reported as broken, with a note saying it was checked without its later arguments, and fails `--ci`. No repair is suggested for it, and `--fix` leaves it alone, since a repair replaces the whole call and would drop the arguments it could not read. When the check matches something, the call as written may still match nothing, so it is reported as skipped, as an interpolated selector is, and does not fail `--ci`. For `Locator`, options that cannot be read may turn shadow piercing off, so the call is broken only when it matches nothing with piercing and without it. A call with an argument the method has no parameter for is always skipped.

Repairs need a fingerprint match, which only a manifest carries, so `--fix` and `--interactive` both require `--manifest`, and the two cannot be combined with each other. A usage error exits `2`.

---

## `motus mcp`

Runs the Model Context Protocol server so an agent can drive a browser through Motus. Serves over stdio by default.

```bash
# Register with Claude Code
claude mcp add motus -- motus mcp

# Show a window, and record what happens
motus mcp --headless false --record-video ./videos --show-cursor

# Run in a container, where Chromium will not start as root without this
motus mcp --browser-arg=--no-sandbox

# Drive a browser that is already running
motus mcp --connect http://127.0.0.1:9222

# Add the coordinate and recording tools to the catalog
motus mcp --caps coordinates,recording

# Add every optional tool group
motus mcp --caps all

# Serve over Streamable HTTP; a non-loopback bind requires a token
motus mcp --http --host 0.0.0.0 --port 8931 --token "$MOTUS_MCP_TOKEN"
```

| Option | Default | Description |
|---|---|---|
| `--headless` | `true` | Run the browser without a visible window. |
| `--channel` | `chromium` | Browser to drive: `chromium`, `chrome`, `edge`, `firefox`. A channel named here has to be installed; the server stops rather than starting another browser in its place. |
| `--executable-path` | none | Start this browser binary instead of resolving one from `--channel`. |
| `--browser-arg` | none | An extra browser command-line argument. Attach the value with `=` and repeat the flag for more: `--browser-arg=--no-sandbox`. |
| `--user-data-dir` | none | Browser profile directory, so cookies and signed-in sessions persist between runs. |
| `--storage-state` | none | Seed every context with the cookies and local storage saved in this file. |
| `--connect` | none | Drive a browser that is already running, given its debugging endpoint (`http://127.0.0.1:9222`) or CDP WebSocket URL. The server never closes it. |
| `--viewport` | `1280x800` | Viewport for every page, as `WIDTHxHEIGHT`. |
| `--user-agent` | browser default | User agent string every page reports. |
| `--locale` | browser default | Locale every page formats dates, numbers, and sorted text with, e.g. `en-GB`. |
| `--timezone` | machine default | Time zone every page reports, e.g. `Europe/Berlin`. |
| `--proxy-server` | none | Send browser traffic through this proxy, e.g. `http://127.0.0.1:8080`. |
| `--proxy-bypass` | none | Comma-separated hosts that skip the proxy. Needs `--proxy-server`. |
| `--timeout` | framework default | How long an element action waits for its target, in milliseconds. `press_key` dispatches a key to the active page and waits for nothing, so it is the one tool this does not reach. |
| `--navigation-timeout` | framework default | How long a navigation waits to finish, in milliseconds. |
| `--settle` | `500` | How long an action waits, after the browser accepts it, for the page to show what it did before the result is written, in milliseconds. `0` describes the page the instant the action returns. |
| `--dialogs` | `ask` | What becomes of a JavaScript dialog: `accept`, `dismiss`, or `ask` to leave it for `handle_dialog`. |
| `--record-video` | none | Record every page into this directory, one MJPEG AVI per page. |
| `--show-cursor` | `false` | Draw an on-screen pointer and click effects into the page so captures show them. Turns on natural mouse motion unless `--natural-mouse` says otherwise. |
| `--natural-mouse` | follows `--show-cursor` | Move along curved, eased paths. Pass `--natural-mouse false` to keep the cursor without it. |
| `--caps` | none | Optional tool groups to advertise on top of the always-available ones: `coordinates`, `recording`, `contexts`, `routing`, or `all` for every group. Separate with commas or repeat the flag, or set `MOTUS_MCP_CAPS` to a comma-separated list. The flag wins over the variable, and the variable over the config file. |
| `--config` | none | Read defaults from this `motus.config.json` file: `--headless`, `--channel`, `--executable-path`, `--viewport`, `--locale`, `--timeout`, and `--caps` (as `mcp.caps`). The command line wins over it. |
| `--http` | `false` | Serve over Streamable HTTP instead of stdio. |
| `--host` | `127.0.0.1` | Interface to bind when `--http` is set. |
| `--port` | `8931` | Port to listen on when `--http` is set. |
| `--token` | none | Bearer token required on every HTTP request, or set `MOTUS_MCP_TOKEN`. Required for a non-loopback bind. |
| `--output-dir` | a directory for this run under the temporary directory | Directory that the tools writing a file resolve their paths inside. Printed to standard error at startup. |
| `--allow-unrestricted-file-access` | `false` | Let tools read and write anywhere on the machine, and open `file://` URLs. |
| `--allow-attach` | `false` | Advertise `browser_attach` and let it point the session at a browser that is already running. Implied by `--connect`; without either, the tool is not in the catalog. |

`--connect` adopts a browser the server did not start, so the options that describe how to start one (`--headless`, `--channel`, `--executable-path`, `--browser-arg`, `--user-data-dir`) and how to build a context (`--viewport`, `--storage-state`, `--user-agent`, `--locale`, `--timezone`, the proxy options, `--record-video`, `--show-cursor`, `--natural-mouse`) no longer apply. Passing them alongside `--connect` reports which were ignored rather than silently dropping them. The timeouts and `--dialogs` describe what a tool call does rather than how a browser starts, so they apply either way.

Combining `--connect` with `--http` is allowed but warned about: HTTP mode otherwise gives each client its own isolated browser, and a shared endpoint points every session at the same one, so clients share tabs and cookies.

By default the server writes artifacts only inside its output directory, reads only from the roots the MCP client reported (or from the working directory and the output directory when it reports none), refuses `file://` URLs, and refuses `browser_attach`. The two `--allow-` options above lift those boundaries.

See [MCP Server](../guides/mcp-server.md) for the tool catalog, and [Attaching to a Running Browser](../guides/attaching-to-a-running-browser.md) for the security implications of an open debugging port.

---

## `motus update-protocol`

Downloads the current Chrome DevTools Protocol definitions and updates the bundled copies.

| Option | Default | Description |
|---|---|---|
| `--version` | latest | Protocol version to fetch. |
| `--dry-run` | `false` | Show the diff without writing files. |
| `--output-dir` | `.` | Directory to write protocol files into. |

---

## See Also

- [Configuration](../guides/configuration.md) -- the `motus.config.json` schema and environment variables behind many of these options
- [Sharding](../guides/sharding.md) -- `--shard` and `shard merge` in context
- [Flaky Tests and Quarantine](../guides/flaky-tests-and-quarantine.md) -- `--retries`, `--retry-policy`, `--quarantine` and `--flaky-history`
- [MCP Server](../guides/mcp-server.md) -- the agent-facing tool catalog
