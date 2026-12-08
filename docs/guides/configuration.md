# Configuration

Motus resolves configuration from three layers, applied in order of increasing precedence:

1. **`motus.config.json`** -- a project-level JSON file discovered by walking up the directory tree.
2. **Environment variables** -- `MOTUS_*` variables that override individual file settings.
3. **Code** -- `LaunchOptions` and `ContextOptions` values passed directly at call sites always win.

Each layer is additive. A value set in a higher-precedence layer is never overwritten by a lower one. If no configuration is present at any layer, Motus starts with built-in defaults and never throws.

---

## motus.config.json

### File Discovery

When Motus initializes, it walks up from `Environment.CurrentDirectory`, checking each directory for a `motus.config.json` file. The first file found is used. If no file is found anywhere in the directory tree, Motus proceeds with defaults. Discovery is performed once at startup and the result is cached for the lifetime of the process.

Under `motus run`, the tests run in a test host process whose current directory is the test assembly's output folder. The test host looks for `motus.config.json` from the directory `motus run` was started in, as the runner does, so both read the same file. Relative paths in the file are resolved later, when they are used, against the output folder. See [`motus run`](../reference/cli.md#motus-run).

### Reading the File

The file may contain `//` and `/* */` comments and trailing commas, and key names are matched in any case, so `"Headless"` and `"headless"` are the same setting. A top-level `$schema` key, which editors use to find a schema, is allowed and ignored.

A file that cannot be read, or that is not valid JSON or holds a value of the wrong type (such as `"headless": "true"`), is reported on standard error, with the path and the reason, and left out: Motus runs with its defaults plus the environment variables, which apply whether or not the file could be read. A key that is not a setting, such as a misspelled `"headles"` or a key from an older Motus, is reported the same way, and the rest of the file applies. Each problem is reported once by each process that reads the file. `motus mcp --config`, which names its file outright, stops instead when that file cannot be read.

### Complete Schema

```json
{
  "motus": "1.0",
  "launch": {
    "headless": true,
    "channel": "Chrome",
    "slowMo": 0,
    "timeout": 30000,
    "executablePath": null
  },
  "context": {
    "locale": "en-US",
    "colorScheme": "Light",
    "recordVideo": false,
    "ignoreHTTPSErrors": false,
    "viewport": {
      "width": 1280,
      "height": 720
    }
  },
  "locator": {
    "timeout": 5000
  },
  "assertions": {
    "timeout": 5000
  },
  "reporter": {
    "default": ["console", "html:test-results/report.html"],
    "ci": ["junit:test-results/junit.xml", "html:test-results/report.html"]
  },
  "recorder": {
    "output": "tests/recorded",
    "framework": "mstest",
    "selectorPriority": ["role", "data-testid", "text", "css"]
  },
  "failure": {
    "screenshot": true,
    "screenshotPath": "test-results/failures",
    "trace": false,
    "tracePath": "test-results/traces"
  },
  "accessibility": {
    "enable": false,
    "mode": "Enforce",
    "auditAfterNavigation": true,
    "auditAfterActions": false,
    "includeWarnings": true,
    "skipRules": []
  },
  "performance": {
    "enable": false,
    "collectAfterNavigation": true,
    "lcp": null,
    "fcp": null,
    "ttfb": null,
    "cls": null,
    "inp": null,
    "jsHeapSize": null,
    "domNodeCount": null
  },
  "coverage": {
    "enable": false,
    "includeJavaScript": true,
    "includeCss": true,
    "js": {
      "lines": null,
      "functions": null
    },
    "css": {
      "rules": null
    }
  },
  "flaky": {
    "retryPolicy": "transient",
    "retries": 0,
    "failOnFlaky": false,
    "historyPath": null,
    "quarantinePath": null
  },
  "shard": {
    "index": null,
    "total": null
  },
  "mcp": {
    "caps": []
  }
}
```

### `launch` Section

Controls how the browser process is started.

| Property | Type | Default | Description |
|---|---|---|---|
| `headless` | `bool` | `true` | Run the browser without a visible window. |
| `channel` | `string` | `null` | Browser channel to use. Accepted values: `Chrome`, `Edge`, `Chromium`, `Firefox`. Case-insensitive. |
| `slowMo` | `int` (ms) | `0` | Add a fixed delay after every browser operation. Useful for visual debugging. |
| `timeout` | `int` (ms) | `30000` | Maximum time to wait for the browser process to start. |
| `executablePath` | `string` | `null` | Path to an exact browser binary, used instead of the resolved or bundled one. A path set in code takes precedence over this. |

#### Pinning a browser

`channel` selects a browser family and takes whatever version is installed, which is what you want on a desk and not what you want in CI: the stable channel moves underneath the suite, and a run that passed last week can fail this week for reasons no commit explains. Pinning fixes the binary instead.

Install an exact Chromium revision, named by its Chrome for Testing version, then point at it:

```bash
motus install --revision 149.0.7827.156
motus run bin/Release/net10.0/MyTests.dll
```

A launch with no `channel` and no `executablePath`, or with `channel` set to `Chromium`, uses the browser `motus install` downloaded last, ahead of any Chrome, Edge or Chromium installed on the machine. `Chrome` and `Edge` still mean the branded browsers. `motus install` also reports the path it installed to. Supplying that path as `launch.executablePath`, or as `MOTUS_EXECUTABLE_PATH` in the environment, makes the choice explicit, and is needed when the install used `--path` or a suite wants a download other than the one installed last. When a revision is given the download URL is constructed for that revision rather than resolved through the stable listing, so the same revision is fetched every time.

On Windows, a browser unzipped into a user directory is granted the file-system permissions its sandbox needs as part of installing or repairing an install. A failure to do so is reported but does not abort the install, since the browser may still run in configurations that do not need those permissions.

### `context` Section

Controls the default browser context created for each test.

| Property | Type | Default | Description |
|---|---|---|---|
| `locale` | `string` | `null` | BCP 47 locale tag applied to the context, e.g. `"en-US"` or `"fr-FR"`. |
| `colorScheme` | `string` | `null` | Preferred color scheme emulated. Accepted values: `Light`, `Dark`, `NoPreference`. Case-insensitive. |
| `recordVideo` | `bool` | `false` | Record a video of every page in the context into `test-results/videos`, relative to the current directory (the test assembly's output folder under `motus run`). To choose the directory or the video size, set `ContextOptions.RecordVideo` in code, which takes precedence. |
| `ignoreHTTPSErrors` | `bool` | `false` | Ignore TLS certificate errors on all requests. |
| `viewport.width` | `int` | `null` | Viewport width in pixels. Both `width` and `height` must be set for the viewport to apply. |
| `viewport.height` | `int` | `null` | Viewport height in pixels. Both `width` and `height` must be set for the viewport to apply. |

The MSTest and NUnit `MotusTestBase` classes give each test this viewport, and 1024x768 only when the file sets none. A test class that overrides `ContextOptions` with a viewport of its own keeps it.

### `locator` Section

Controls the default behavior of element locators.

| Property | Type | Default | Description |
|---|---|---|---|
| `timeout` | `int` (ms) | `30000` | Maximum time a locator action, such as a click or a fill, waits for its element when neither the call nor the locator's `LocatorOptions.Timeout` gives one. Locators chained from a locator keep its timeout. |

A selector names its own strategy with a prefix such as `text=`, `role=` or `data-testid=`, and a selector without one is CSS, so there is no locator setting for strategy order. The order the recorder and `motus codegen` try strategies in is `recorder.selectorPriority`.

### `assertions` Section

Controls the default timeout used by Motus assertion helpers.

| Property | Type | Default | Description |
|---|---|---|---|
| `timeout` | `int` (ms) | `null` | Maximum time to wait for an assertion condition to become true. |

### `reporter` Section

Selects the reporters `motus run` uses when no `--reporter` is given on the command line. Each entry takes the same form as a `--reporter` value: `console`, `junit:<path>`, `html:<path>` or `trx:<path>`. An entry that is not one of these stops the run with an error before any test starts.

| Property | Type | Default | Description |
|---|---|---|---|
| `default` | `string[]` | `null` | Reporters used outside CI, and in CI when `ci` is not set. With neither set, the run reports to the console. |
| `ci` | `string[]` | `null` | Reporters used when a CI environment is detected. When set, this list replaces `default` in CI. |

A CI environment is one where the `CI` environment variable is set to anything other than an empty value, `false` or `0`, as most build services set it, or where `TF_BUILD` is set, as Azure Pipelines sets it.

### `recorder` Section

Defaults for `motus record` and `motus codegen`. An option given on the command line wins over the matching setting.

| Property | Type | Default | Description |
|---|---|---|---|
| `output` | `string` | `null` | Directory `motus record` writes `recorded-test.cs` and its selector manifest to when `--output` is not given. It is created if it does not exist. |
| `framework` | `string` | `null` | Test framework `motus record` generates code for when `--framework` is not given: `mstest` (the default), `xunit` or `nunit`. Any other value stops the command before the browser opens. |
| `selectorPriority` | `string[]` | `null` | Selector strategies `motus record` and `motus codegen` try first, in order, when `--selector-priority` is not given. The built-in strategies are `data-testid`, `role`, `text`, `css` and `xpath`; those not named follow in their usual order. A name that matches no strategy stops the command with an error. |

### `failure` Section

Controls automatic diagnostics captured when a test fails.

| Property | Type | Default | Description |
|---|---|---|---|
| `screenshot` | `bool` | `null` | Take a screenshot on test failure. |
| `screenshotPath` | `string` | `null` | Directory to write failure screenshots. |
| `trace` | `bool` | `null` | Capture a Playwright-compatible trace archive on test failure. |
| `tracePath` | `string` | `null` | Directory to write trace archives. |

Inside the MSTest and NUnit base classes, files are named after the failing test, for example `trace-CheckoutTests.PaysByCard-20261004-221501-123.zip` and `failure-CheckoutTests.PaysByCard-20261004-221501-123.png`, and are attached to the test's result. See [Artifact names](./testing-frameworks.md#artifact-names) for how names are cleaned, shortened, and kept unique.

### `accessibility` Section

Controls the built-in accessibility audit hook. When enabled, Motus runs axe-style audits automatically at the points configured below.

| Property | Type | Default | Description |
|---|---|---|---|
| `enable` | `bool` | `false` | Master switch for the accessibility audit hook. |
| `mode` | `string` | `"Enforce"` | How violations are handled. Accepted values: `Off`, `Warn`, `Enforce`. `Enforce` fails the test on error-severity violations, and on warning-severity ones while `includeWarnings` is `true`. `Warn` logs them without failing. `Off` disables auditing regardless of `enable`. A value that names no mode keeps the default. See [Where enforcement happens](./accessibility-testing.md#where-enforcement-happens). |
| `auditAfterNavigation` | `bool` | `true` | Run an audit after each page navigation. |
| `auditAfterActions` | `bool` | `false` | Run an audit after mutating actions such as click, fill, and selectOption. |
| `includeWarnings` | `bool` | `true` | Treat warning-severity findings as failures alongside errors (when mode is `Enforce`). |
| `skipRules` | `string[]` | `null` | Rule IDs to exclude from every audit, e.g. `["a11y-color-contrast"]`. |

### `performance` Section

Controls the built-in performance metrics collector and budget thresholds. When enabled, Motus collects Core Web Vitals and supplementary metrics during test execution. Metric thresholds form the budget that `ToMeetPerformanceBudgetAsync` checks when a test has no `[PerformanceBudget]` attribute, and that reporters evaluate metrics against. Under `motus run`, a test that goes over them fails only when `--perf-budget` is given.

| Property | Type | Default | Description |
|---|---|---|---|
| `enable` | `bool` | `false` | Enable the performance metrics collector. |
| `collectAfterNavigation` | `bool` | `true` | Collect metrics after each page navigation. |
| `lcp` | `number` | `null` | Maximum Largest Contentful Paint in milliseconds. |
| `fcp` | `number` | `null` | Maximum First Contentful Paint in milliseconds. |
| `ttfb` | `number` | `null` | Maximum Time to First Byte in milliseconds. |
| `cls` | `number` | `null` | Maximum Cumulative Layout Shift score (unitless). |
| `inp` | `number` | `null` | Maximum Interaction to Next Paint in milliseconds. |
| `jsHeapSize` | `number` | `null` | Maximum JavaScript heap size in bytes. |
| `domNodeCount` | `number` | `null` | Maximum DOM node count. |

### `coverage` Section

Controls the built-in JavaScript and CSS coverage collector, and the thresholds that turn a coverage number into a build failure.

| Property | Type | Default | Description |
|---|---|---|---|
| `enable` | `bool` | `false` | Enable the coverage collector. |
| `includeJavaScript` | `bool` | `true` | Collect JavaScript line coverage through the CDP Profiler domain. |
| `includeCss` | `bool` | `true` | Collect CSS rule usage through the CDP CSS domain. |
| `js` | `object` | `null` | JavaScript thresholds. See below. |
| `css` | `object` | `null` | CSS thresholds. See below. |

| `js` property | Type | Default | Description |
|---|---|---|---|
| `lines` | `number` | `null` | Minimum acceptable line coverage percentage, 0 to 100. The run fails when aggregate line coverage falls below it. |
| `functions` | `number` | `null` | Reserved. The value is accepted and carried through, but the aggregator reports line-level statistics only, so nothing is currently evaluated against it. Setting it has no effect on whether a run passes. |

| `css` property | Type | Default | Description |
|---|---|---|---|
| `rules` | `number` | `null` | Minimum acceptable rule usage percentage, 0 to 100. The run fails when aggregate CSS rule usage falls below it. |

A threshold that is `null` is not evaluated at all, so coverage can be collected and reported without gating anything. When a threshold is set and missed, `motus run` prints the metric, the actual value and the limit, and exits non-zero.

#### Turning it on, and where thresholds come from

The two halves are configured in different places, which is easy to trip over:

- **Collection and output formats** come from the CLI. `motus run --coverage console` enables the collector for that run and selects the format. Repeat the flag for more than one, for example `--coverage console --coverage html:./coverage`.
- **Thresholds** come only from `motus.config.json`. There is no command-line option or environment variable for them, so a run that should fail below 80% lines needs `coverage.js.lines` in the file.

```json
{
  "coverage": {
    "js": { "lines": 80 },
    "css": { "rules": 50 }
  }
}
```

```bash
motus run bin/Release/net10.0/MyTests.dll --coverage console
```

Setting `enable` in the file turns the collector on without the flag, which is useful when every run should collect. The flag is still what selects an output format, so a config-only setup collects and enforces thresholds while printing no per-file table.

#### What produces no data

Two cases return an empty result rather than an error, and both look identical to a run with nothing to measure:

- **A transport without CDP.** Coverage uses the Profiler and CSS domains, so a Firefox session driven over WebDriver BiDi cannot supply it. The collector reports a diagnostic saying so and yields an empty set instead of failing.
- **A page that is never closed.** Coverage is taken when a page closes, so a test that leaves its browser to be torn down by process exit produces nothing. Tests built on the supplied fixtures close their context per test and are unaffected; a test that launches its own browser should close the context, not just dispose it.

### `flaky` Section

Controls retries, flake detection, and quarantine for `motus run`. See [Flaky Tests and Quarantine](flaky-tests-and-quarantine.md) for how these interact.

| Property | Type | Default | Description |
|---|---|---|---|
| `retryPolicy` | `string` | `transient` | Which failures `retries` re-runs. `transient` re-runs only a test whose browser, page or frame closed under it; `flake` re-runs any failure and labels a test that then passes as flaky. |
| `retries` | `int` | `0` | Extra attempts for a failing test. Flake detection needs at least 1. |
| `failOnFlaky` | `bool` | `false` | Exit non-zero when any test is flaky. By default a flaky test passes the run with a warning. |
| `historyPath` | `string` | `null` | Path to a JSON file accumulating per-test run, failure, and flaky-pass counts across runs. |
| `quarantinePath` | `string` | `null` | Path to a quarantine list file, one fully qualified test name per line. |

### `shard` Section

Splits the suite across independent runs. Both values must be set for sharding to take effect. See [Sharding](sharding.md).

| Property | Type | Default | Description |
|---|---|---|---|
| `index` | `int` | `null` | 1-based index of this shard. |
| `total` | `int` | `null` | Total number of shards. |

The `--shard <index>/<total>` command-line option takes precedence over both.

### `mcp` Section

Settings for the MCP server, read when `motus mcp --config <file>` names this file. See [MCP Server](mcp-server.md).

| Property | Type | Default | Description |
|---|---|---|---|
| `caps` | `string[]` | `null` | Optional tool groups the server advertises on top of the ones it always has: `coordinates`, `recording`, `contexts`, `routing`, or `all` for every group. Also settable as `MOTUS_MCP_CAPS`, a comma-separated list of the same names. |

`--caps` on the command line replaces this list rather than adding to it, and `MOTUS_MCP_CAPS` sits between the two: the flag wins over the variable, and the variable over the file, the same way every other setting is ordered. Unlike the rest of the file, this section is read only when `--config` names the file: the server is launched by an agent client from whatever directory that client happens to be in, so a file found by walking up from there would be somebody else's settings. The variable is read either way, which is what makes it the simpler place to name the groups from a client's launch configuration.

---

## Environment Variables

Environment variables apply after the config file is parsed and override any matching file values. They are read once at startup.

Boolean variables accept `true`, `false`, `1`, or `0` (case-insensitive). Integer variables accept any parseable integer string.

| Variable | Config Equivalent | Type | Description |
|---|---|---|---|
| `MOTUS_HEADLESS` | `launch.headless` | `bool` | Run the browser headlessly. |
| `MOTUS_CHANNEL` | `launch.channel` | `string` | Browser channel (`Chrome`, `Edge`, `Chromium`, `Firefox`). |
| `MOTUS_SLOWMO` | `launch.slowMo` | `int` (ms) | Per-operation delay in milliseconds. |
| `MOTUS_LAUNCH_TIMEOUT` | `launch.timeout` | `int` (ms) | Browser startup timeout. |
| `MOTUS_LOCALE` | `context.locale` | `string` | BCP 47 locale tag for the browser context. |
| `MOTUS_COLOR_SCHEME` | `context.colorScheme` | `string` | Color scheme emulation (`Light`, `Dark`, `NoPreference`). |
| `MOTUS_IGNORE_HTTPS_ERRORS` | `context.ignoreHTTPSErrors` | `bool` | Ignore TLS certificate errors. |
| `MOTUS_LOCATOR_TIMEOUT` | `locator.timeout` | `int` (ms) | Default locator wait timeout. |
| `MOTUS_ASSERTIONS_TIMEOUT` | `assertions.timeout` | `int` (ms) | Default assertion wait timeout. |
| `MOTUS_FAILURES_SCREENSHOT` | `failure.screenshot` | `bool` | Take a screenshot on failure. |
| `MOTUS_FAILURES_SCREENSHOT_PATH` | `failure.screenshotPath` | `string` | Directory for failure screenshots. |
| `MOTUS_FAILURES_TRACE` | `failure.trace` | `bool` | Capture a trace archive on failure. |
| `MOTUS_FAILURES_TRACE_PATH` | `failure.tracePath` | `string` | Directory for trace archives. |
| `MOTUS_ACCESSIBILITY_ENABLE` | `accessibility.enable` | `bool` | Enable the accessibility audit hook. |
| `MOTUS_ACCESSIBILITY_MODE` | `accessibility.mode` | `string` | Audit violation handling mode (`Off`, `Warn`, `Enforce`). |
| `MOTUS_PERFORMANCE_ENABLE` | `performance.enable` | `bool` | Enable the performance metrics collector. |
| `MOTUS_PERFORMANCE_LCP` | `performance.lcp` | `double` | Maximum LCP in milliseconds. |
| `MOTUS_PERFORMANCE_FCP` | `performance.fcp` | `double` | Maximum FCP in milliseconds. |
| `MOTUS_PERFORMANCE_TTFB` | `performance.ttfb` | `double` | Maximum TTFB in milliseconds. |
| `MOTUS_PERFORMANCE_CLS` | `performance.cls` | `double` | Maximum CLS score. |
| `MOTUS_PERFORMANCE_INP` | `performance.inp` | `double` | Maximum INP in milliseconds. |
| `MOTUS_PERFORMANCE_JS_HEAP_SIZE` | `performance.jsHeapSize` | `long` | Maximum JS heap size in bytes. |
| `MOTUS_PERFORMANCE_DOM_NODE_COUNT` | `performance.domNodeCount` | `int` | Maximum DOM node count. |
| `MOTUS_EXECUTABLE_PATH` | `launch.executablePath` | `string` | Path to an exact browser binary. |
| `MOTUS_COVERAGE_ENABLE` | `coverage.enable` | `bool` | Enable code coverage collection. |
| `MOTUS_COVERAGE_INCLUDE_JS` | `coverage.includeJavaScript` | `bool` | Include JavaScript coverage. |
| `MOTUS_COVERAGE_INCLUDE_CSS` | `coverage.includeCss` | `bool` | Include CSS coverage. |
| `MOTUS_FLAKY_RETRY_POLICY` | `flaky.retryPolicy` | `string` | Which failures are retried (`transient`, `flake`). |
| `MOTUS_FLAKY_RETRIES` | `flaky.retries` | `int` | Extra attempts for a failing test. |
| `MOTUS_FLAKY_FAIL` | `flaky.failOnFlaky` | `bool` | Exit non-zero when any test is flaky. |
| `MOTUS_FLAKY_HISTORY` | `flaky.historyPath` | `string` | Path to the flake history file. |
| `MOTUS_FLAKY_QUARANTINE` | `flaky.quarantinePath` | `string` | Path to the quarantine list file. |
| `MOTUS_SHARD_INDEX` | `shard.index` | `int` | 1-based index of this shard. |
| `MOTUS_SHARD_TOTAL` | `shard.total` | `int` | Total number of shards. |
| `MOTUS_MCP_CAPS` | `mcp.caps` | `string` | Optional tool groups `motus mcp` advertises, as a comma-separated list, or `all` for every group. `--caps` wins over it. |
| `MOTUS_PROTOCOL_LOG` | _(none; code only, as `ProtocolLog`)_ | `string` | Log every CDP or WebDriver BiDi message to this file, or to the standard error stream when set to `stderr`. See [Troubleshooting with the protocol log](#troubleshooting-with-the-protocol-log). |

> `MOTUS_PROTOCOL_LOG` is the one variable read on every launch and connect rather than once at startup, so a long-running host such as `motus mcp` picks a change up the next time it connects to a browser. It has no config file key, because a debugging switch is not something to commit.

> Not all config file sections have environment variable coverage. `reporter`, `recorder`, `context.viewport`, `context.recordVideo`, `accessibility.auditAfterNavigation`, `accessibility.auditAfterActions`, `accessibility.includeWarnings`, `accessibility.skipRules`, `performance.collectAfterNavigation`, and the `coverage.js` and `coverage.css` thresholds are file-only settings. Use the config file for those.

> For `flaky` and `shard`, command-line options on `motus run` are a further layer above environment variables: `--retries`, `--retry-policy`, `--fail-on-flaky`, `--quarantine`, `--flaky-history`, and `--shard` each win over the file and the environment.

---

## Layered Resolution

Configuration is resolved in this order, where later layers take precedence:

```
motus.config.json  <  environment variables  <  LaunchOptions / ContextOptions (code)
```

**Layer 1 -- File.** `motus.config.json` provides project-wide baseline settings shared across all runs and committed to source control.

**Layer 2 -- Environment variables.** `MOTUS_*` variables overlay the file settings at runtime. This layer is intended for CI pipelines and per-machine overrides that should not be committed.

**Layer 3 -- Code.** `LaunchOptions` and `ContextOptions` values passed directly at call sites are the highest-priority layer. A value explicitly set in code is never overwritten by any lower layer.

---

## ConfigMerge Behavior

`ConfigMerge` applies the file-and-environment-resolved config onto a `LaunchOptions` or `ContextOptions` instance only when the instance still holds its default value. The rule is: **do not overwrite a value the caller already set**.

The merge checks are per-property:

- `Headless`: the config value is applied only when `options.Headless` is still `true` (the default). If the caller passes `Headless = false`, the config file cannot re-enable it.
- `Channel`: applied only when `options.Channel is null`.
- `ExecutablePath`: applied only when `options.ExecutablePath is null`, whatever the channel says.
- `SlowMo`: applied only when `options.SlowMo == 0`.
- `Timeout`: applied only when `options.Timeout == 30000` (the default).
- `Locale`: applied only when `options.Locale is null`.
- `ColorScheme`: applied only when `options.ColorScheme is null`.
- `IgnoreHTTPSErrors`: a config value of `true` is applied when `options.IgnoreHTTPSErrors` is `false`. A config value of `false` never overrides a caller-set `true`.
- `Viewport`: applied only when `options.Viewport is null`. Both `width` and `height` must be non-null in the config for a viewport to be applied.
- `RecordVideo`: a config value of `true` records into `test-results/videos`, applied only when `options.RecordVideo is null`.
- `Accessibility`: the entire `AccessibilityOptions` object is applied only when `options.Accessibility is null`.
- `Performance`: the entire `PerformanceOptions` object is applied only when `options.Performance is null`.
- `Coverage`: the entire `CoverageOptions` object is applied only when `options.Coverage is null`.

---

## LaunchOptions

`LaunchOptions` is a `sealed record` in `Motus.Abstractions`. Construct it with `with`-expressions or object initializer syntax.

| Property | Type | Default | Description |
|---|---|---|---|
| `Headless` | `bool` | `true` | Run the browser without a visible window. |
| `Channel` | `BrowserChannel?` | `null` | Browser distribution channel. Values: `Chrome`, `Edge`, `Chromium`, `Firefox`. |
| `ExecutablePath` | `string?` | `null` | Path to a browser executable. Overrides the bundled browser when set. |
| `Args` | `IReadOnlyList<string>?` | `null` | Additional command-line arguments passed to the browser process. |
| `SlowMo` | `int` | `0` | Milliseconds to add after every browser operation. |
| `Timeout` | `int` | `30000` | Maximum time in milliseconds to wait for the browser process to start. |
| `UserDataDir` | `string?` | `null` | Path to a browser user-data directory. Enables persistent sessions. |
| `HandleSIGINT` | `bool` | `true` | Close the browser when the process receives SIGINT, or Ctrl+C on Windows. |
| `HandleSIGTERM` | `bool` | `true` | Close the browser when the process receives SIGTERM or SIGHUP. Unix only. |
| `IgnoreDefaultArgs` | `IReadOnlyList<string>?` | `null` | Default browser arguments to suppress, matched exactly. See [Default browser arguments](#default-browser-arguments). |
| `DownloadsPath` | `string?` | `null` | Directory for browser-initiated file downloads. |
| `Plugins` | `IReadOnlyList<IPlugin>?` | `null` | Plugin instances loaded into every browser context created from this launch. |
| `Accessibility` | `AccessibilityOptions?` | `null` | Accessibility audit hook configuration. Disabled when `null`. |
| `Performance` | `PerformanceOptions?` | `null` | Performance metrics collector configuration. Disabled when `null`. |
| `Coverage` | `CoverageOptions?` | `null` | JavaScript and CSS coverage collector configuration. Disabled when `null`. |
| `ProtocolLog` | `ProtocolLogOptions?` | `null` | Protocol log configuration. Disabled when `null`, unless `MOTUS_PROTOCOL_LOG` names a destination. Also on `ConnectOptions`. |
| `LogSink` | `Action<MotusLogEntry>?` | `null` | Receives every message written to a plugin's `IMotusLogger`, and the errors the engine logs when a plugin throws. When `null`, warnings and errors go to the standard error stream and informational messages are dropped. |

### Default browser arguments

A Chromium browser Motus launches starts with these switches, before any in `Args`:

| Switch | Why |
|---|---|
| `--disable-background-networking` | Stops update checks and other traffic a test did not ask for. |
| `--disable-background-timer-throttling` | Keeps a page's timers at full speed when the browser thinks it is in the background. |
| `--disable-backgrounding-occluded-windows` | Keeps a page visible when its window is covered by another. |
| `--disable-client-side-phishing-detection` | Stops phishing checks from loading models and making requests. |
| `--disable-default-apps` | Skips installing the default apps into a new profile. |
| `--disable-extensions` | Starts without extensions. |
| `--disable-hang-monitor` | Stops the "page unresponsive" dialog from appearing over a paused page. |
| `--disable-popup-blocking` | Lets a page open popups, so tests can drive them. |
| `--disable-prompt-on-repost` | Reloads a page reached by POST without asking. |
| `--disable-renderer-backgrounding` | Keeps a page's renderer process at normal priority. |
| `--disable-sync` | Turns off account sync. |
| `--disable-translate` | Turns off the translation prompt. |
| `--metrics-recording-only` | Records usage metrics without uploading them. |
| `--no-first-run` | Skips the first-run experience. |
| `--safebrowsing-disable-auto-update` | Stops Safe Browsing list downloads. |

The transport (`--remote-debugging-pipe`, or `--remote-debugging-port` on Windows), `--user-data-dir`, and `--headless=new` or the headed-mode switches are added as well. They are not defaults in the sense above, and `IgnoreDefaultArgs` does not remove them.

The three backgrounding switches matter most in a test that uses more than one context, such as an admin and a visitor. Each context gets a window of its own, and without them opening and closing a second context could leave a page in the first one marked hidden: `document.visibilityState` reads `hidden`, `visibilitychange` handlers run, timers are throttled, and `requestAnimationFrame`, `ResizeObserver` and `IntersectionObserver` callbacks stop. The symptom is a timeout in code waiting for any of those, a long way from the cause.

To test backgrounding itself, name the switches in `IgnoreDefaultArgs`. Each entry is matched against a default exactly, so one switch can go and the rest stay:

```csharp
await using var browser = await MotusLauncher.LaunchAsync(new LaunchOptions
{
    IgnoreDefaultArgs =
    [
        "--disable-backgrounding-occluded-windows",
        "--disable-renderer-backgrounding",
        "--disable-background-timer-throttling",
    ],
});
```

Motus passes no `--disable-features` or `--enable-features` switch of its own. Chromium honors only the last of a repeated feature-list switch, so one passed in `Args` is the only one the browser sees.

Every page Motus opens on Chromium also has focus emulated through CDP, so `document.hasFocus()` is true and focus events fire in each page of a run at once, rather than only in whichever window the browser last brought forward. This is not a launch switch and `IgnoreDefaultArgs` does not affect it. It does not apply to Firefox, which has no equivalent in WebDriver BiDi, or to pages in a context that was already open in a browser Motus attached to. See [Attaching to a Running Browser](attaching-to-a-running-browser.md#known-traps).

A Firefox browser Motus launches gets its own, much shorter, list of defaults, which `IgnoreDefaultArgs` filters the same way.

### AccessibilityOptions

Nested under `LaunchOptions.Accessibility`. A `null` value disables the hook entirely.

| Property | Type | Default | Description |
|---|---|---|---|
| `Enable` | `bool` | `false` | Master switch for the accessibility audit hook. |
| `Mode` | `AccessibilityMode` | `Enforce` | How violations are handled: `Off`, `Warn`, or `Enforce`. |
| `AuditAfterNavigation` | `bool` | `true` | Run an audit after each page navigation. |
| `AuditAfterActions` | `bool` | `false` | Run an audit after click, fill, and selectOption. |
| `IncludeWarnings` | `bool` | `true` | Count warning-severity findings as failures when mode is `Enforce`. |
| `SkipRules` | `IReadOnlyList<string>?` | `null` | Rule IDs excluded from every audit. |

### PerformanceOptions

Nested under `LaunchOptions.Performance`. A `null` value disables the collector entirely.

| Property | Type | Default | Description |
|---|---|---|---|
| `Enable` | `bool` | `false` | Enable the performance metrics collector. |
| `CollectAfterNavigation` | `bool` | `true` | Collect metrics after each page navigation. |

Budget thresholds are not part of `PerformanceOptions`. They are configured via the `[PerformanceBudget]` attribute or the `performance` section in `motus.config.json`.

### ProtocolLogOptions

Nested under `LaunchOptions.ProtocolLog` and `ConnectOptions.ProtocolLog`. A `null` value leaves the decision to `MOTUS_PROTOCOL_LOG`. Options that name neither a `Path` nor a `Sink` take their destination from the variable and keep their other settings, so a test can fix its own limits and still be switched on from outside.

| Property | Type | Default | Description |
|---|---|---|---|
| `Path` | `string?` | `null` | File to append the log to, or `"stderr"`. `"stdout"` is refused. |
| `Sink` | `Action<string>?` | `null` | Receives each line, without a newline, on a background task. May be set together with `Path`. |
| `MaxValueLength` | `int` | `1024` | Longest a JSON string may be before it is trimmed. Zero or less turns trimming off. |
| `RedactSecrets` | `bool` | `true` | Replace authorization and cookie headers, cookie values, passwords and request bodies. There is no environment variable for this. |

`Sink` is how the log reaches an `ILogger` without Motus taking a dependency on one:

```csharp
var browser = await MotusLauncher.LaunchAsync(new LaunchOptions
{
    ProtocolLog = new ProtocolLogOptions { Sink = line => logger.LogTrace("{Line}", line) }
});
```

---

## ContextOptions

`ContextOptions` is a `sealed record` in `Motus.Abstractions`. It describes a single browser context.

| Property | Type | Default | Description |
|---|---|---|---|
| `Viewport` | `ViewportSize?` | `null` | Viewport dimensions. `null` disables the default viewport. |
| `Locale` | `string?` | `null` | BCP 47 locale tag, e.g. `"en-US"`. |
| `TimezoneId` | `string?` | `null` | IANA timezone identifier, e.g. `"America/New_York"`. Not currently mapped from the config file; set in code. |
| `Geolocation` | `Geolocation?` | `null` | Geolocation to emulate. Not currently mapped from the config file; set in code. |
| `Permissions` | `IReadOnlyList<string>?` | `null` | Browser permissions granted to all pages in the context. Not currently mapped from the config file; set in code. |
| `ColorScheme` | `ColorScheme?` | `null` | Preferred color scheme. Values: `Light`, `Dark`, `NoPreference`. |
| `UserAgent` | `string?` | `null` | Custom user-agent string. Not currently mapped from the config file; set in code. |
| `IgnoreHTTPSErrors` | `bool` | `false` | Ignore TLS certificate errors on all requests. |
| `HttpCredentials` | `HttpCredentials?` | `null` | Credentials for HTTP authentication. Not currently mapped from the config file; set in code. |
| `Proxy` | `ProxySettings?` | `null` | Proxy settings for this context. Not currently mapped from the config file; set in code. |
| `RecordVideo` | `RecordVideoOptions?` | `null` | Video recording settings. |
| `StorageState` | `StorageState?` | `null` | Pre-seeded cookies and local storage. Not currently mapped from the config file; set in code. |
| `ExtraHttpHeaders` | `IDictionary<string, string>?` | `null` | Extra HTTP headers sent with every request. Not currently mapped from the config file; set in code. |
| `BaseURL` | `string?` | `null` | Base URL for relative navigations. Not currently mapped from the config file; set in code. |
| `ShowCursor` | `bool` | `false` | Draw an on-screen pseudo-cursor in every page of the context, so screenshots and recordings show where actions occur. Follows the element's CSS cursor style and renders a click effect. Not currently mapped from the config file; set in code. |
| `NaturalMouseMotion` | `bool` | `false` | Move the mouse along a curved, eased, time-spaced path instead of jumping to the target, so motion looks human and the page receives a realistic event stream. Adds latency to every move. Not currently mapped from the config file; set in code. |

Synthetic input never moves the real pointer, so a capture shows no cursor at all unless `ShowCursor` draws one into the page.

![A settings page captured with ShowCursor on, the drawn pointer resting on the checkbox label it has just clicked](images/configuration-show-cursor.png)

---

## Example: CI Configuration via Environment Variables

The following shell snippet configures Motus for a headless CI run with aggressive diagnostics and no slow-down:

```sh
export MOTUS_HEADLESS=true
export MOTUS_CHANNEL=Chrome
export MOTUS_SLOWMO=0
export MOTUS_LAUNCH_TIMEOUT=60000
export MOTUS_ASSERTIONS_TIMEOUT=10000
export MOTUS_FAILURES_SCREENSHOT=true
export MOTUS_FAILURES_SCREENSHOT_PATH=test-results/failures
export MOTUS_FAILURES_TRACE=true
export MOTUS_FAILURES_TRACE_PATH=test-results/traces
export MOTUS_ACCESSIBILITY_ENABLE=true
export MOTUS_ACCESSIBILITY_MODE=Enforce
export MOTUS_PERFORMANCE_ENABLE=true
export MOTUS_PERFORMANCE_LCP=2500
export MOTUS_PERFORMANCE_CLS=0.1
```

No `motus.config.json` is required on the CI agent. These variables provide a complete runtime configuration without touching source control.

---

## Example: motus.config.json for Headed Debugging

Use this config during local development to run in a visible browser window with slowed-down interactions and automatic screenshots on failure:

```json
{
  "motus": "1.0",
  "launch": {
    "headless": false,
    "channel": "Chrome",
    "slowMo": 150
  },
  "context": {
    "viewport": {
      "width": 1440,
      "height": 900
    }
  },
  "failure": {
    "screenshot": true,
    "screenshotPath": "test-results/debug-failures"
  },
  "assertions": {
    "timeout": 10000
  }
}
```

Commit this file or add it to `.gitignore` depending on whether the whole team uses the same local settings. A CI agent that sets `MOTUS_HEADLESS=true` runs headless even with this file present, because environment variables take precedence over the file. Only the settings the agent sets are overridden: the channel, `slowMo`, screenshot and assertion settings from the file still apply unless the agent sets their variables too.

---

## Troubleshooting with the protocol log

When a test hangs or fails in a way that does not make sense, the first question is usually whether Motus sent the wrong thing or the browser answered strangely. The protocol log settles it. It records every command Motus sends to the browser and every message the browser sends back, over CDP for Chromium browsers and WebDriver BiDi for Firefox, launched or attached, from tests, the CLI and the MCP server alike.

Turn it on with an environment variable, which needs no code change:

```bash
MOTUS_PROTOCOL_LOG=./motus-protocol.log dotnet test
```

```powershell
$env:MOTUS_PROTOCOL_LOG = "motus-protocol.log"; dotnet test
```

Or from code, through `LaunchOptions.ProtocolLog` or `ConnectOptions.ProtocolLog` (see [ProtocolLogOptions](#protocollogoptions)):

```csharp
await using var browser = await MotusLauncher.LaunchAsync(new LaunchOptions
{
    ProtocolLog = new ProtocolLogOptions { Path = "motus-protocol.log" }
});
```

Set the variable to `stderr` to write to the standard error stream instead of a file. `stdout` is refused with a warning, because standard output carries the MCP server's JSON-RPC channel and the test runner's report, and a log line there would corrupt either.

### Reading a log

This excerpt is from a run, on an older Motus on macOS, that typed into an input and then hung. Long session ids and payloads are cut here for width; a real log has them in full.

```text
# motus protocol log, pid 73696, 2026-10-09T18:08:01.696Z
2026-10-09T18:08:01.699Z c1 open cdp-pipe pid 73717
2026-10-09T18:08:01.750Z c1 -> #1 - Browser.getVersion {}
2026-10-09T18:08:02.297Z c1 <- #1 - Browser.getVersion 548.4ms {"protocolVersion":"1.3","product":"Chrome/154.0.8037.98",...}
2026-10-09T18:08:02.785Z c1 -> #11 3A92...6C82372 Network.setExtraHTTPHeaders {"headers":{"Authorization":"<redacted>"}}
2026-10-09T18:08:02.786Z c1 <- #11 3A92...6C82372 Network.setExtraHTTPHeaders 1.2ms {}
2026-10-09T18:08:02.819Z c1 <- event 3A92...6C82372 Network.requestWillBeSentExtraInfo {"requestId":"0C71...","associatedCookies":[{"cookie":{"name":"sess","value":"<redacted>",...}}],...}
2026-10-09T18:08:02.977Z c1 -> #23 3A92...6C82372 Input.dispatchKeyEvent {"type":"rawKeyDown","code":"KeyB","key":"b","windowsVirtualKeyCode":66,"nativeVirtualKeyCode":66,"location":0}
2026-10-09T18:08:02.986Z c1 <- #23 3A92...6C82372 Input.dispatchKeyEvent 8.6ms {}
2026-10-09T18:08:02.986Z c1 -> #24 3A92...6C82372 Input.dispatchKeyEvent {"type":"char","text":"b","unmodifiedText":"b","code":"KeyB","key":"b",...}
2026-10-09T18:08:06.589Z c1 <- #24 3A92...6C82372 Input.dispatchKeyEvent 3603.5ms {}
2026-10-09T18:08:06.590Z c1 -> #25 3A92...6C82372 Input.dispatchKeyEvent {"type":"keyUp","code":"KeyB","key":"b",...}
2026-10-09T18:08:07.316Z c1 -> #26 - Browser.getVersion {}
2026-10-09T18:08:17.321Z c1 xx #26 - Browser.getVersion cancelled after 10004.3ms
2026-10-09T18:08:17.328Z c1 xx #25 3A92...6C82372 Input.dispatchKeyEvent unanswered after 10738.7ms
2026-10-09T18:08:17.332Z c1 closed by Motus
```

Read from the bottom: the key up for `b` (`#25`) was sent and never answered, and the browser stopped answering anything else too, including the `Browser.getVersion` probe Motus sends to check that a browser is alive. The character before it had already taken 3.6 seconds. The sequence itself is complete and in order, so the next place to look is inside each event. There it is: the key down (`#23`) carries `nativeVirtualKeyCode` set to 66, the Windows key code for B, which Chrome on macOS reads as a Mac key code for a different key, so the browser saw a key held down that was never let up and flooded the page with key presses until it stopped answering. That one field, visible in a single line, is the answer the log exists to give. Motus no longer sends it.

Each line starts with a UTC timestamp and a connection tag (`c1`, `c2`, ...) that tells apart the browsers of one process sharing a file. Then comes one of:

| Line | Meaning |
|---|---|
| `open <kind> <target>` | A connection opened: `cdp-pipe` with the browser's process id, or `cdp-ws` and `bidi-ws` with the endpoint's host and port. The endpoint's path is never logged, since it is what grants control of the browser. |
| `-> #<id> <session> <method> <params>` | A command sent. `<session>` is the CDP session id in full, or `-` for the browser itself and for every BiDi command. |
| `<- #<id> <session> <method> <elapsed> <result>` | Its response, with how long it took. An error response shows `error <code> "<message>"` in place of the result. |
| `<- event <session> <method> <params>` | An event. Every event the browser sends is logged, whether anything in Motus listens for it or not. |
| `xx #<id> <session> <method> <reason> after <elapsed>` | A command that ended with no response: `cancelled`, `timed out`, or `unanswered` when the connection went first. |
| `<- #<id> - (no pending command) <result>` | A response to a command that had already given up waiting. |
| `<- malformed <text>` | A message that was not JSON, which Motus drops. |
| `closed <reason>` | The connection ended: `by the browser`, `by Motus`, or with the error that ended it. |

Commands are logged as they go onto the wire, under the same lock that orders sends, so the order of `->` lines is the order the browser received them in, and a command always appears before its response.

### What is trimmed

A JSON string longer than 1024 characters keeps its start and ends with a count of what was cut, such as `"iVBORw0KGgo…[+2868 chars]"`. That covers screenshots, PDFs, screencast frames, trace chunks, response bodies and the scripts Motus injects, and the payload stays valid JSON. A payload still larger than 64 KB once trimmed, such as a DOM or accessibility tree, is cut at that size and ends with `…[+<n> bytes]`; such a line is no longer valid JSON. `ProtocolLogOptions.MaxValueLength` changes the string limit.

### What is redacted, and what is not

By default these are replaced with `<redacted>` before a line is written, in both directions and in events nobody asked for:

- `Authorization`, `Proxy-Authorization`, `Cookie` and `Set-Cookie` headers, and any header whose name contains `auth`, `token`, `secret`, `api-key` or `apikey`, whether headers come keyed by name or as name and value pairs.
- Raw header text (`headersText`, `requestHeadersText`, `binaryResponseHeaders`) and `cookieLine`.
- Cookie values, in `Network.setCookie` and `Network.getCookies`, in `Storage` and BiDi `storage` commands, and in the cookies the browser attaches to network events.
- Any property named `password`, which covers HTTP authentication answered through `Fetch.continueWithAuth`.
- Request bodies (`postData` and `postDataEntries` on CDP, and the `body` of a BiDi `network.continueRequest`, which is where a route's `PostData` override goes on Firefox), shown only as their length, because a login form posts its password there.

These are **not** redacted, because a log without them could not show what the browser was asked to do:

- Typed keystrokes: every `Input.dispatchKeyEvent` and `Input.insertText`, and BiDi `input.performActions`.
- Filled values. `FillAsync` passes the value, password fields included, as an argument to `Runtime.callFunctionOn`.
- Script source and arguments for `EvaluateAsync` and everything built on it.
- URLs, including their query strings, and page content returned in results.

**Treat a protocol log as sensitive.** It holds whatever the test typed or filled. Read it before attaching it to an issue. Be careful with `stderr` in CI: the standard error stream usually ends up in the build log, and the build logs of a public repository are public. `RedactSecrets = false` turns redaction off; it can only be set in code, so logging secrets always takes a deliberate change.

### Where lines go

- A file is opened for appending, never truncated. Each process starts its part with a `# motus protocol log, pid <pid>` header, so several test processes or shards can share one path. Each write takes a lock that every process logging to that path shares and lands at the current end of the file, so lines from different processes interleave without overwriting each other, a batch of whole lines at a time. Give each process its own path if the interleaving gets in the way.
- On macOS and Linux a new file is readable and writable by its owner only. On Windows it takes the permissions of its directory.
- Lines are written by a background task and flushed as soon as the queue empties, so the file is current to within moments and a killed process loses almost nothing. When the last browser logging to a file is disposed, every line has been written and the file is closed.
- A file that cannot be opened is reported once on standard error, and the browser launches without a log rather than failing.
- When the log is off, it costs nothing beyond a null check per message.

The log is verbose: with network events on, every request produces several lines, and coverage or video recording add a stream of their own. Filter it with `grep` on the method name, or on a session id to follow one page.

---

## See Also

- [Getting Started](../getting-started.md)
- [Plugins and Extensibility](../extensions/getting-started.md)
- [Accessibility Testing](./accessibility-testing.md)
- [Performance Testing](./performance-testing.md)
- [Testing Frameworks](./testing-frameworks.md)
- [Sharding](./sharding.md)
- [Flaky Tests and Quarantine](./flaky-tests-and-quarantine.md)
- [Transport and Protocol Layer](../architecture/transport-and-protocol.md)
