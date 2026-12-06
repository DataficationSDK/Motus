using Motus.Abstractions;

namespace Motus.Cli.Services;

/// <summary>
/// A Motus locator call extracted from a C# source file by <see cref="SelectorParser"/>.
/// <see cref="Selector"/> is the call's first argument; the arguments after it, which
/// narrow what the call matches, are carried separately so the call can be checked
/// exactly as the test makes it.
/// </summary>
internal sealed record ParsedSelector(
    string Selector,
    string LocatorMethod,
    string SourceFile,
    int SourceLine,
    bool IsInterpolated)
{
    /// <summary>The <c>name</c> argument of a <c>GetByRole</c> call, when it passes one.</summary>
    public string? Name { get; init; }

    /// <summary>
    /// The <c>exact</c> argument of a <c>GetByText</c>, <c>GetByLabel</c>, <c>GetByPlaceholder</c>,
    /// <c>GetByTitle</c> or <c>GetByAltText</c> call, when it passes one.
    /// </summary>
    public bool? Exact { get; init; }

    /// <summary>The options argument of a <c>Locator</c> call, when it passes one.</summary>
    public LocatorOptions? Options { get; init; }

    /// <summary>
    /// The arguments after the first, as written in the source, for display. Null when the
    /// call passes only its first argument.
    /// </summary>
    public string? Arguments { get; init; }

    /// <summary>
    /// Why the call cannot be checked as written, when one of its later arguments is not a
    /// value the parser can read. Checking the call without that argument would test a
    /// broader locator than the one the test runs, so the call is reported as skipped.
    /// </summary>
    public string? SkipReason { get; init; }
}

/// <summary>
/// Aggregate result of parsing one or more C# source files for Motus locator calls.
/// </summary>
internal sealed record SelectorParseResult(
    IReadOnlyList<ParsedSelector> Selectors,
    IReadOnlyList<SelectorParseWarning> Warnings);

/// <summary>
/// Diagnostic emitted when a locator call cannot be statically extracted
/// (interpolated string, dynamic argument, etc.).
/// </summary>
internal sealed record SelectorParseWarning(
    string SourceFile,
    int SourceLine,
    string Message);
