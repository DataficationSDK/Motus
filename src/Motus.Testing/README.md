# Motus.Testing

Shared browser fixture for [Motus](https://github.com/DataficationSDK/Motus) test framework integrations.

## Overview

Provides the framework-agnostic `BrowserFixture` that manages browser launch, retry logic for transient CI failures, and context isolation. The three test framework packages (MSTest, xUnit, NUnit) build on top of this. Also includes `FailureTracing` for automatic trace capture on test failure.

### Components

| Class | Description |
|-------|-------------|
| `BrowserFixture` | Launches a browser in up to 3 attempts, auto-restarts on crash, exposes `NewContextAsync` for per-test isolation. At most four contexts from `NewContextAsync` are open at once across the process, counted over every `BrowserFixture`; a further call waits for one to be returned through `CloseContextAsync` |
| `FailureTracing` | Starts tracing before a test and saves the trace ZIP to `test-results/traces/` only when the test fails; exposes the saved `TracePath` and failure `ScreenshotPaths` |
| `TestReporting` | Tells the reporters plugins registered on a test's browser context when the test starts and ends, and names the test for the accessibility and performance events the context reports. The MSTest and NUnit base classes call it for every test |

### Failure Tracing Configuration

Tracing is enabled via `motus.config.json` (`failure.trace: true`) or the `MOTUS_FAILURES_TRACE` environment variable. The output path is configurable via `failure.tracePath`.

Construct `FailureTracing` with a test name, typically `"{Class}.{Method}"`, to name its artifacts after the test: `trace-{Class}.{Method}-yyyyMMdd-HHmmss-fff.zip` and `failure-{Class}.{Method}-yyyyMMdd-HHmmss-fff.png`. Names are reduced to characters that are safe on every OS and in CI artifact uploads, long names are shortened with a hash, and a name already taken gets a `-2`, `-3` suffix. Without a name, files keep the timestamp-only form.

## Installation

```shell
dotnet add package Motus.Testing
```

This package depends on [Motus](https://www.nuget.org/packages/Motus) and [Motus.Abstractions](https://www.nuget.org/packages/Motus.Abstractions). Most consumers should install one of the framework-specific packages instead:

- [Motus.Testing.MSTest](https://www.nuget.org/packages/Motus.Testing.MSTest) (MSTest 3) or [Motus.Testing.MSTest.v4](https://www.nuget.org/packages/Motus.Testing.MSTest.v4) (MSTest 4)
- [Motus.Testing.xUnit](https://www.nuget.org/packages/Motus.Testing.xUnit)
- [Motus.Testing.NUnit](https://www.nuget.org/packages/Motus.Testing.NUnit)
