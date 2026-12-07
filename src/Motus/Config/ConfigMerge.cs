using Motus.Abstractions;

namespace Motus;

internal static class ConfigMerge
{
    internal const string DefaultVideoDir = "test-results/videos";

    internal static LaunchOptions ApplyConfig(LaunchOptions options)
        => ApplyConfig(options, MotusConfigLoader.Config);

    /// <summary>
    /// Applied against a given configuration rather than the loaded one, so what the merging does
    /// can be read and tested without a file or an environment standing behind it.
    /// </summary>
    internal static LaunchOptions ApplyConfig(LaunchOptions options, MotusRootConfig config)
    {
        var result = options;

        var launch = config.Launch;
        if (launch is not null)
        {
            if (options.Headless && launch.Headless.HasValue)
                result = result with { Headless = launch.Headless.Value };

            if (options.Channel is null && launch.Channel is not null
                && Enum.TryParse<BrowserChannel>(launch.Channel, ignoreCase: true, out var channel))
                result = result with { Channel = channel };

            // An explicit path outranks a channel, so this is set whatever the channel says. Code
            // that named a path itself still wins, as everywhere else here.
            if (options.ExecutablePath is null && launch.ExecutablePath is { Length: > 0 } executablePath)
                result = result with { ExecutablePath = executablePath };

            if (options.SlowMo == 0 && launch.SlowMo.HasValue)
                result = result with { SlowMo = launch.SlowMo.Value };

            if (options.Timeout == 30_000 && launch.Timeout.HasValue)
                result = result with { Timeout = launch.Timeout.Value };
        }

        var a11y = config.Accessibility;
        if (a11y is not null && options.Accessibility is null)
        {
            // A value that names no mode keeps the default. Taking what a failed parse leaves behind
            // would be Off, and a typo would then switch auditing off without a word.
            var mode = AccessibilityMode.Enforce;
            if (a11y.Mode is not null
                && Enum.TryParse<AccessibilityMode>(a11y.Mode, ignoreCase: true, out var parsed)
                && Enum.IsDefined(parsed))
                mode = parsed;

            result = result with
            {
                Accessibility = new AccessibilityOptions
                {
                    Enable = a11y.Enable ?? false,
                    Mode = mode,
                    AuditAfterNavigation = a11y.AuditAfterNavigation ?? true,
                    AuditAfterActions = a11y.AuditAfterActions ?? false,
                    IncludeWarnings = a11y.IncludeWarnings ?? true,
                    SkipRules = a11y.SkipRules,
                }
            };
        }

        var perf = config.Performance;
        if (perf is not null && options.Performance is null)
        {
            result = result with
            {
                Performance = new PerformanceOptions
                {
                    Enable = perf.Enable ?? false,
                    CollectAfterNavigation = perf.CollectAfterNavigation ?? true,
                }
            };
        }

        var cov = config.Coverage;
        if (cov is not null && options.Coverage is null)
        {
            result = result with
            {
                Coverage = new CoverageOptions
                {
                    Enable = cov.Enable ?? false,
                    IncludeJavaScript = cov.IncludeJavaScript ?? true,
                    IncludeCss = cov.IncludeCss ?? true,
                    JsLineThreshold = cov.Js?.Lines,
                    JsFunctionThreshold = cov.Js?.Functions,
                    CssRuleThreshold = cov.Css?.Rules,
                }
            };
        }

        return result;
    }

    internal static CoverageOptions? ToCoverageOptions(MotusCoverageConfig? cfg)
    {
        if (cfg is null)
            return null;

        return new CoverageOptions
        {
            Enable = cfg.Enable ?? false,
            IncludeJavaScript = cfg.IncludeJavaScript ?? true,
            IncludeCss = cfg.IncludeCss ?? true,
            JsLineThreshold = cfg.Js?.Lines,
            JsFunctionThreshold = cfg.Js?.Functions,
            CssRuleThreshold = cfg.Css?.Rules,
        };
    }

    internal static PerformanceBudget? ToBudget(MotusPerformanceConfig? cfg)
    {
        if (cfg is null)
            return null;

        if (cfg.Lcp is null && cfg.Fcp is null && cfg.Ttfb is null &&
            cfg.Cls is null && cfg.Inp is null && cfg.JsHeapSize is null &&
            cfg.DomNodeCount is null)
            return null;

        return new PerformanceBudget
        {
            Lcp = cfg.Lcp,
            Fcp = cfg.Fcp,
            Ttfb = cfg.Ttfb,
            Cls = cfg.Cls,
            Inp = cfg.Inp,
            JsHeapSize = cfg.JsHeapSize,
            DomNodeCount = cfg.DomNodeCount,
        };
    }

    internal static ContextOptions ApplyConfig(ContextOptions options)
    {
        var context = MotusConfigLoader.Config.Context;
        if (context is null)
            return options;

        var result = options;

        if (options.Locale is null && context.Locale is not null)
            result = result with { Locale = context.Locale };

        if (options.ColorScheme is null && context.ColorScheme is not null
            && Enum.TryParse<ColorScheme>(context.ColorScheme, ignoreCase: true, out var scheme))
            result = result with { ColorScheme = scheme };

        if (!options.IgnoreHTTPSErrors && context.IgnoreHTTPSErrors is true)
            result = result with { IgnoreHTTPSErrors = true };

        if (options.Viewport is null && context.Viewport is { Width: not null, Height: not null })
            result = result with { Viewport = new ViewportSize(context.Viewport.Width.Value, context.Viewport.Height.Value) };

        // The file turns recording on but names no directory, so videos go beside the failure
        // screenshots and traces. Options set in code, a directory among them, win as always.
        if (options.RecordVideo is null && context.RecordVideo is true)
            result = result with { RecordVideo = new RecordVideoOptions { Dir = DefaultVideoDir } };

        return result;
    }
}
