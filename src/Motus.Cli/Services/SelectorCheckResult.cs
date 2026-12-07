using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Motus.Cli.Services;

[JsonConverter(typeof(JsonStringEnumConverter<SelectorCheckStatus>))]
internal enum SelectorCheckStatus
{
    Healthy,
    Broken,
    Ambiguous,
    Skipped,
}

/// <summary>
/// Outcome of validating a single parsed selector against a live page.
/// </summary>
internal sealed record SelectorCheckResult(
    SelectorCheckStatus Status,
    string Selector,
    string LocatorMethod,
    string SourceFile,
    int SourceLine,
    string PageUrl,
    int MatchCount,
    string? Suggestion,
    string? Note)
{
    /// <summary>
    /// The arguments of the locator call after <see cref="Selector"/>, as written in the source,
    /// such as <c>name: "Save"</c>. Null when the call passes only its first argument.
    /// </summary>
    public string? Arguments { get; init; }

    /// <summary>Ranked list of repair suggestions (first is top).</summary>
    public IReadOnlyList<RepairSuggestion>? Suggestions { get; init; }

    /// <summary>True when a repair was applied to the source file by <c>--fix</c>.</summary>
    public bool Fixed { get; init; }

    /// <summary>The suggestion fragment actually written to source (when <see cref="Fixed"/>).</summary>
    public string? AppliedSuggestion { get; init; }

    /// <summary>Diagnostic message if an attempted fix failed.</summary>
    public string? FixError { get; init; }
}

[JsonSerializable(typeof(List<SelectorCheckResult>))]
[JsonSerializable(typeof(SelectorCheckResult))]
[JsonSerializable(typeof(RepairSuggestion))]
[JsonSerializable(typeof(IReadOnlyList<RepairSuggestion>))]
[JsonSerializable(typeof(List<RepairSuggestion>))]
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[ExcludeFromCodeCoverage]
internal sealed partial class CheckResultsJsonContext : JsonSerializerContext;
