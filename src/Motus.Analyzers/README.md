# Motus.Analyzers

Roslyn analyzers and code fixes for [Motus](https://github.com/DataficationSDK/Motus) test projects. Catches common browser automation mistakes at compile time.

## Overview

These analyzers flag patterns that cause flaky or incorrect browser tests, with automated code fixes where possible. They run during normal compilation and appear as warnings or suggestions in your IDE.

### Diagnostics

| ID | Severity | Description | Code Fix |
|----|----------|-------------|----------|
| MOT001 | Warning | Async Motus call not awaited | Adds `await` |
| MOT002 | Warning | `Task.Delay` or `Thread.Sleep` used as implicit wait | Replaces with `WaitForLoadStateAsync` |
| MOT003 | Info | CSS selector is fragile (deeply nested, chained `:nth-child`, or auto-generated class names) | -- |
| MOT004 | Warning | `IBrowser` or `IBrowserContext` created but not disposed | Wraps in `await using` |
| MOT005 | Warning | Locator created but never acted upon | -- |
| MOT006 | Warning | Deprecated selector syntax used | -- |
| MOT007 | Warning | Navigation called without waiting for load state | -- |

## Installation

```shell
dotnet add package Motus.Analyzers
```

The package is a development dependency that holds only the analyzer assembly, so the command adds it with `PrivateAssets="all"`. The rules run when your project builds, nothing is copied into its output, and nothing flows on to projects that reference it. Neither [Motus](https://www.nuget.org/packages/Motus) nor the test framework packages include it: add it to each project you want analyzed. Versions 1.1.0 and earlier packed the assembly as an ordinary library, and referencing them runs no rules.
