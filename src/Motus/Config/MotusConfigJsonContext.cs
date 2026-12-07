using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Motus;

[JsonSerializable(typeof(MotusRootConfig))]
[JsonSerializable(typeof(MotusFailureConfig))]
[JsonSerializable(typeof(MotusAssertionsConfig))]
[JsonSerializable(typeof(MotusLaunchConfig))]
[JsonSerializable(typeof(MotusContextConfig))]
[JsonSerializable(typeof(MotusViewportConfig))]
[JsonSerializable(typeof(MotusLocatorConfig))]
[JsonSerializable(typeof(MotusReporterConfig))]
[JsonSerializable(typeof(MotusRecorderConfig))]
[JsonSerializable(typeof(MotusAccessibilityConfig))]
[JsonSerializable(typeof(MotusPerformanceConfig))]
[JsonSerializable(typeof(MotusCoverageConfig))]
[JsonSerializable(typeof(MotusCoverageJsConfig))]
[JsonSerializable(typeof(MotusCoverageCssConfig))]
[JsonSerializable(typeof(MotusFlakyConfig))]
[JsonSerializable(typeof(MotusShardConfig))]
[JsonSerializable(typeof(MotusMcpConfig))]
// The file is written by hand, so it is read the way people write it: with comments, a trailing
// comma, and names in whatever case the writer chose.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[ExcludeFromCodeCoverage]
internal sealed partial class MotusConfigJsonContext : JsonSerializerContext;
