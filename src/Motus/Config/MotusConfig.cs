using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Motus;

internal sealed record MotusFailureConfig(
    bool? Screenshot = null,
    string? ScreenshotPath = null,
    bool? Trace = null,
    string? TracePath = null);

internal sealed record MotusAssertionsConfig(
    int? Timeout = null);

internal sealed record MotusLaunchConfig(
    bool? Headless = null,
    string? Channel = null,
    int? SlowMo = null,
    int? Timeout = null,
    string? ExecutablePath = null);

internal sealed record MotusContextConfig(
    string? Locale = null,
    string? ColorScheme = null,
    bool? RecordVideo = null,
    bool? IgnoreHTTPSErrors = null,
    MotusViewportConfig? Viewport = null);

internal sealed record MotusViewportConfig(
    int? Width = null,
    int? Height = null);

internal sealed record MotusLocatorConfig(
    int? Timeout = null);

internal sealed record MotusReporterConfig(
    string[]? Default = null,
    string[]? Ci = null);

internal sealed record MotusRecorderConfig(
    string? Output = null,
    string? Framework = null,
    string[]? SelectorPriority = null);

internal sealed record MotusAccessibilityConfig(
    bool? Enable = null,
    string? Mode = null,
    bool? AuditAfterNavigation = null,
    bool? AuditAfterActions = null,
    bool? IncludeWarnings = null,
    string[]? SkipRules = null);

internal sealed record MotusPerformanceConfig(
    bool? Enable = null,
    bool? CollectAfterNavigation = null,
    double? Lcp = null,
    double? Fcp = null,
    double? Ttfb = null,
    double? Cls = null,
    double? Inp = null,
    long? JsHeapSize = null,
    int? DomNodeCount = null);

internal sealed record MotusCoverageJsConfig(
    double? Lines = null,
    double? Functions = null);

internal sealed record MotusCoverageCssConfig(
    double? Rules = null);

internal sealed record MotusCoverageConfig(
    bool? Enable = null,
    bool? IncludeJavaScript = null,
    bool? IncludeCss = null,
    MotusCoverageJsConfig? Js = null,
    MotusCoverageCssConfig? Css = null);

internal sealed record MotusFlakyConfig(
    string? RetryPolicy = null,
    int? Retries = null,
    bool? FailOnFlaky = null,
    string? HistoryPath = null,
    string? QuarantinePath = null);

internal sealed record MotusShardConfig(
    int? Index = null,
    int? Total = null);

internal sealed record MotusMcpConfig(
    string[]? Caps = null);

internal sealed record MotusRootConfig(
    string? Motus = null,
    MotusLaunchConfig? Launch = null,
    MotusContextConfig? Context = null,
    MotusLocatorConfig? Locator = null,
    MotusReporterConfig? Reporter = null,
    MotusAssertionsConfig? Assertions = null,
    MotusRecorderConfig? Recorder = null,
    MotusFailureConfig? Failure = null,
    MotusAccessibilityConfig? Accessibility = null,
    MotusPerformanceConfig? Performance = null,
    MotusCoverageConfig? Coverage = null,
    MotusFlakyConfig? Flaky = null,
    MotusShardConfig? Shard = null,
    MotusMcpConfig? Mcp = null);

internal static class MotusConfigLoader
{
    private static readonly Lazy<MotusRootConfig> _config = new(Load);

    // A configuration that stands in for the loaded one, for the code that set it and whatever that
    // code awaits. It is scoped to the flow rather than the process because the loaded configuration
    // is shared by everything else running at the same time.
    private static readonly AsyncLocal<MotusRootConfig?> _scoped = new();

    // Editors look for a file's JSON schema under this key, so a file may carry it without it being
    // a setting.
    private const string SchemaKey = "$schema";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    internal static MotusRootConfig Config => _scoped.Value ?? _config.Value;

    /// <summary>
    /// Makes <paramref name="config"/> the configuration the calling code, and anything it awaits,
    /// reads through <see cref="Config"/>, until the result is disposed.
    /// </summary>
    internal static IDisposable Use(MotusRootConfig config)
    {
        var previous = _scoped.Value;
        _scoped.Value = config;
        return new ScopedConfig(previous);
    }

    internal static MotusRootConfig LoadFrom(string? json, Func<string, string?>? envReader = null)
    {
        var config = DeserializeJson(json);
        return ApplyEnvironmentVariables(config, envReader ?? Environment.GetEnvironmentVariable);
    }

    private static MotusRootConfig Load()
        => LoadFile(FindFile(), Environment.GetEnvironmentVariable, message => Console.Error.WriteLine(message));

    /// <summary>
    /// Reads the file at <paramref name="path"/>, when there is one, and lays the environment over
    /// it. Loading never fails: a file that cannot be read or parsed is reported through
    /// <paramref name="warn"/> and left out, and the environment still applies, so that one stray
    /// character in a committed file does not also take away the overrides a build sets. Keys the
    /// file has that no setting matches are reported the same way.
    /// </summary>
    internal static MotusRootConfig LoadFile(string? path, Func<string, string?> envReader, Action<string> warn)
    {
        var config = new MotusRootConfig();
        if (path is not null)
        {
            try
            {
                var json = File.ReadAllText(path);
                config = DeserializeJson(json);
                foreach (var key in FindUnknownKeys(json))
                    warn($"Motus: {path} has a key '{key}' that is not a setting, so it has no effect.");
            }
            catch (Exception ex)
            {
                config = new MotusRootConfig();
                warn($"Motus: {path} could not be read and is ignored; settings from the environment still apply. {ex.Message}");
            }
        }

        return ApplyEnvironmentVariables(config, envReader);
    }

    private static string? FindFile()
    {
        var dir = Environment.CurrentDirectory;
        while (dir is not null)
        {
            var configPath = Path.Combine(dir, "motus.config.json");
            if (File.Exists(configPath))
                return configPath;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    /// <summary>
    /// The keys in <paramref name="json"/> that no setting matches, each as its path from the root,
    /// such as <c>launch.headles</c>. Matching is by the same rules the file is read with.
    /// </summary>
    internal static IReadOnlyList<string> FindUnknownKeys(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        var unknown = new List<string>();
        using var document = JsonDocument.Parse(json, DocumentOptions);
        CollectUnknownKeys(document.RootElement, MotusConfigJsonContext.Default.MotusRootConfig, prefix: null, unknown);
        return unknown;
    }

    private static void CollectUnknownKeys(JsonElement element, JsonTypeInfo typeInfo, string? prefix, List<string> unknown)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return;

        foreach (var property in element.EnumerateObject())
        {
            if (prefix is null && property.NameEquals(SchemaKey))
                continue;

            var path = prefix is null ? property.Name : $"{prefix}.{property.Name}";
            var setting = typeInfo.Properties.FirstOrDefault(
                p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));

            if (setting is null)
            {
                unknown.Add(path);
                continue;
            }

            if (MotusConfigJsonContext.Default.GetTypeInfo(setting.PropertyType) is { Kind: JsonTypeInfoKind.Object } section)
                CollectUnknownKeys(property.Value, section, path, unknown);
        }
    }

    private static MotusRootConfig DeserializeJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new MotusRootConfig();

        var config = JsonSerializer.Deserialize(json, MotusConfigJsonContext.Default.MotusRootConfig);
        return config ?? new MotusRootConfig();
    }

    private static MotusRootConfig ApplyEnvironmentVariables(MotusRootConfig config, Func<string, string?>? envReader)
    {
        if (envReader is null)
            return config;

        var launch = config.Launch ?? new MotusLaunchConfig();
        var launchChanged = false;

        if (TryParseBool(envReader("MOTUS_HEADLESS"), out var headless))
        { launch = launch with { Headless = headless }; launchChanged = true; }

        if (envReader("MOTUS_CHANNEL") is { Length: > 0 } channel)
        { launch = launch with { Channel = channel }; launchChanged = true; }

        if (TryParseInt(envReader("MOTUS_SLOWMO"), out var slowMo))
        { launch = launch with { SlowMo = slowMo }; launchChanged = true; }

        if (TryParseInt(envReader("MOTUS_LAUNCH_TIMEOUT"), out var launchTimeout))
        { launch = launch with { Timeout = launchTimeout }; launchChanged = true; }

        // A named browser on the machine is whichever one the machine happens to have that day. This
        // says exactly which binary to run, which is how a suite pins its browser the way it pins
        // its packages, and how a build says what it actually tested against.
        if (envReader("MOTUS_EXECUTABLE_PATH") is { Length: > 0 } executablePath)
        { launch = launch with { ExecutablePath = executablePath }; launchChanged = true; }

        var context = config.Context ?? new MotusContextConfig();
        var contextChanged = false;

        if (envReader("MOTUS_LOCALE") is { Length: > 0 } locale)
        { context = context with { Locale = locale }; contextChanged = true; }

        if (envReader("MOTUS_COLOR_SCHEME") is { Length: > 0 } colorScheme)
        { context = context with { ColorScheme = colorScheme }; contextChanged = true; }

        if (TryParseBool(envReader("MOTUS_IGNORE_HTTPS_ERRORS"), out var ignoreHttps))
        { context = context with { IgnoreHTTPSErrors = ignoreHttps }; contextChanged = true; }

        var locator = config.Locator ?? new MotusLocatorConfig();
        var locatorChanged = false;

        if (TryParseInt(envReader("MOTUS_LOCATOR_TIMEOUT"), out var locatorTimeout))
        { locator = locator with { Timeout = locatorTimeout }; locatorChanged = true; }

        var assertions = config.Assertions ?? new MotusAssertionsConfig();
        var assertionsChanged = false;

        if (TryParseInt(envReader("MOTUS_ASSERTIONS_TIMEOUT"), out var assertionsTimeout))
        { assertions = assertions with { Timeout = assertionsTimeout }; assertionsChanged = true; }

        var failure = config.Failure ?? new MotusFailureConfig();
        var failureChanged = false;

        if (TryParseBool(envReader("MOTUS_FAILURES_SCREENSHOT"), out var screenshot))
        { failure = failure with { Screenshot = screenshot }; failureChanged = true; }

        if (envReader("MOTUS_FAILURES_SCREENSHOT_PATH") is { Length: > 0 } screenshotPath)
        { failure = failure with { ScreenshotPath = screenshotPath }; failureChanged = true; }

        if (TryParseBool(envReader("MOTUS_FAILURES_TRACE"), out var trace))
        { failure = failure with { Trace = trace }; failureChanged = true; }

        if (envReader("MOTUS_FAILURES_TRACE_PATH") is { Length: > 0 } tracePath)
        { failure = failure with { TracePath = tracePath }; failureChanged = true; }

        var accessibility = config.Accessibility ?? new MotusAccessibilityConfig();
        var accessibilityChanged = false;

        if (TryParseBool(envReader("MOTUS_ACCESSIBILITY_ENABLE"), out var a11yEnable))
        { accessibility = accessibility with { Enable = a11yEnable }; accessibilityChanged = true; }

        if (envReader("MOTUS_ACCESSIBILITY_MODE") is { Length: > 0 } a11yMode)
        { accessibility = accessibility with { Mode = a11yMode }; accessibilityChanged = true; }

        var performance = config.Performance ?? new MotusPerformanceConfig();
        var performanceChanged = false;

        if (TryParseBool(envReader("MOTUS_PERFORMANCE_ENABLE"), out var perfEnable))
        { performance = performance with { Enable = perfEnable }; performanceChanged = true; }

        if (TryParseDouble(envReader("MOTUS_PERFORMANCE_LCP"), out var perfLcp))
        { performance = performance with { Lcp = perfLcp }; performanceChanged = true; }

        if (TryParseDouble(envReader("MOTUS_PERFORMANCE_FCP"), out var perfFcp))
        { performance = performance with { Fcp = perfFcp }; performanceChanged = true; }

        if (TryParseDouble(envReader("MOTUS_PERFORMANCE_TTFB"), out var perfTtfb))
        { performance = performance with { Ttfb = perfTtfb }; performanceChanged = true; }

        if (TryParseDouble(envReader("MOTUS_PERFORMANCE_CLS"), out var perfCls))
        { performance = performance with { Cls = perfCls }; performanceChanged = true; }

        if (TryParseDouble(envReader("MOTUS_PERFORMANCE_INP"), out var perfInp))
        { performance = performance with { Inp = perfInp }; performanceChanged = true; }

        if (TryParseLong(envReader("MOTUS_PERFORMANCE_JS_HEAP_SIZE"), out var perfHeap))
        { performance = performance with { JsHeapSize = perfHeap }; performanceChanged = true; }

        if (TryParseInt(envReader("MOTUS_PERFORMANCE_DOM_NODE_COUNT"), out var perfDom))
        { performance = performance with { DomNodeCount = perfDom }; performanceChanged = true; }

        var coverage = config.Coverage ?? new MotusCoverageConfig();
        var coverageChanged = false;

        if (TryParseBool(envReader("MOTUS_COVERAGE_ENABLE"), out var coverageEnable))
        { coverage = coverage with { Enable = coverageEnable }; coverageChanged = true; }

        if (TryParseBool(envReader("MOTUS_COVERAGE_INCLUDE_JS"), out var coverageJs))
        { coverage = coverage with { IncludeJavaScript = coverageJs }; coverageChanged = true; }

        if (TryParseBool(envReader("MOTUS_COVERAGE_INCLUDE_CSS"), out var coverageCss))
        { coverage = coverage with { IncludeCss = coverageCss }; coverageChanged = true; }

        var flaky = config.Flaky ?? new MotusFlakyConfig();
        var flakyChanged = false;

        if (envReader("MOTUS_FLAKY_RETRY_POLICY") is { Length: > 0 } retryPolicy)
        { flaky = flaky with { RetryPolicy = retryPolicy }; flakyChanged = true; }

        if (TryParseInt(envReader("MOTUS_FLAKY_RETRIES"), out var flakyRetries))
        { flaky = flaky with { Retries = flakyRetries }; flakyChanged = true; }

        if (TryParseBool(envReader("MOTUS_FLAKY_FAIL"), out var failOnFlaky))
        { flaky = flaky with { FailOnFlaky = failOnFlaky }; flakyChanged = true; }

        if (envReader("MOTUS_FLAKY_HISTORY") is { Length: > 0 } historyPath)
        { flaky = flaky with { HistoryPath = historyPath }; flakyChanged = true; }

        if (envReader("MOTUS_FLAKY_QUARANTINE") is { Length: > 0 } quarantinePath)
        { flaky = flaky with { QuarantinePath = quarantinePath }; flakyChanged = true; }

        var shard = config.Shard ?? new MotusShardConfig();
        var shardChanged = false;

        if (TryParseInt(envReader("MOTUS_SHARD_INDEX"), out var shardIndex))
        { shard = shard with { Index = shardIndex }; shardChanged = true; }

        if (TryParseInt(envReader("MOTUS_SHARD_TOTAL"), out var shardTotal))
        { shard = shard with { Total = shardTotal }; shardChanged = true; }

        return config with
        {
            Launch = launchChanged ? launch : config.Launch,
            Context = contextChanged ? context : config.Context,
            Locator = locatorChanged ? locator : config.Locator,
            Assertions = assertionsChanged ? assertions : config.Assertions,
            Failure = failureChanged ? failure : config.Failure,
            Accessibility = accessibilityChanged ? accessibility : config.Accessibility,
            Performance = performanceChanged ? performance : config.Performance,
            Coverage = coverageChanged ? coverage : config.Coverage,
            Flaky = flakyChanged ? flaky : config.Flaky,
            Shard = shardChanged ? shard : config.Shard,
        };
    }

    private static bool TryParseBool(string? value, out bool result)
    {
        if (value is not null)
        {
            var lower = value.Trim().ToLowerInvariant();
            if (lower is "true" or "1") { result = true; return true; }
            if (lower is "false" or "0") { result = false; return true; }
        }
        result = default;
        return false;
    }

    private static bool TryParseInt(string? value, out int result)
    {
        if (value is not null && int.TryParse(value.Trim(), out result))
            return true;
        result = default;
        return false;
    }

    private static bool TryParseDouble(string? value, out double result)
    {
        if (value is not null && double.TryParse(value.Trim(), System.Globalization.CultureInfo.InvariantCulture, out result))
            return true;
        result = default;
        return false;
    }

    private static bool TryParseLong(string? value, out long result)
    {
        if (value is not null && long.TryParse(value.Trim(), out result))
            return true;
        result = default;
        return false;
    }

    private sealed class ScopedConfig(MotusRootConfig? previous) : IDisposable
    {
        public void Dispose() => _scoped.Value = previous;
    }
}
