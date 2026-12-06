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
    /// value the parser can read. Checking the call without that argument tests a broader
    /// locator than the one the test runs, so a match there says nothing about the call, and
    /// the call is reported as skipped unless <see cref="CheckWithoutLaterArguments"/> lets
    /// the broader locator show that it is broken.
    /// </summary>
    public string? SkipReason { get; init; }

    /// <summary>
    /// True when the argument behind <see cref="SkipReason"/> is the <c>name</c> of
    /// <c>GetByRole</c>, the <c>exact</c> of a text method or the options of <c>Locator</c>.
    /// None of those can make a call match an element it does not match without them, apart
    /// from options that turn shadow piercing off, so the call is checked without its later
    /// arguments, and a <c>Locator</c> call both with piercing and without it: when that
    /// matches nothing, the call as written matches nothing and is broken. False for an
    /// argument the method has no parameter for, whose effect on the call cannot be known.
    /// </summary>
    public bool CheckWithoutLaterArguments { get; init; }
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
