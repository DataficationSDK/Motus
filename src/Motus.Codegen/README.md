# Motus.Codegen

Roslyn incremental source generator for the [Motus](https://github.com/DataficationSDK/Motus) browser automation framework.

## Overview

This generator produces two categories of code at compile time. First, when a project passes `browser_protocol.json` and `js_protocol.json` to the compiler as `AdditionalFiles`, as the Motus engine's own build does, it emits strongly-typed C# bindings for every CDP domain, enabling NativeAOT compatibility without runtime reflection. Second, it scans for types annotated with `[MotusPlugin]` and emits a module initializer that registers them with `PluginDiscovery`, so plugins are discovered at startup with no assembly scanning.

### Generated Output

- **CDP domain bindings** emitted as `Motus.Protocol.<DomainName>Domain.g.cs` for each protocol domain
- **Plugin registry** emitted as `MotusPluginRegistry.g.cs` with a module initializer

### Plugin Diagnostics

| ID | Severity | Description |
|----|----------|-------------|
| MOTUS001 | Warning | `[MotusPlugin]` on an abstract class |
| MOTUS002 | Warning | `[MotusPlugin]` on a class that does not implement `IPlugin` |
| MOTUS003 | Warning | `[MotusPlugin]` on a class without a public parameterless constructor |
| MOTUS004 | Warning | `[MotusPlugin]` on a generic class |

A class reported by any of these is left out of the generated registry.

## Installation

You do not need to add this package. The generator ships inside [Motus.Abstractions](https://www.nuget.org/packages/Motus.Abstractions) as an analyzer, so it runs in every project that references `Motus.Abstractions`, directly or through [Motus](https://www.nuget.org/packages/Motus) or one of the test framework packages, and `[MotusPlugin]` types are registered with no further setup.

This package carries the generator as an ordinary library rather than as an analyzer, so referencing it on its own does not run the generator.
