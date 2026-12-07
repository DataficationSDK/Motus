namespace Motus.Cli.Services.Reporters;

/// <summary>
/// Chooses the reporter specs for a run.
/// </summary>
internal static class ReporterSelection
{
    private static readonly string[] Fallback = ["console"];

    /// <summary>
    /// The specs given with <c>--reporter</c> when there are any. Otherwise the configuration's
    /// <c>reporter.ci</c> on a build server and <c>reporter.default</c> elsewhere, with
    /// <c>reporter.default</c> standing in for a <c>ci</c> list that is not set. Otherwise the
    /// console.
    /// </summary>
    internal static string[] Resolve(
        string[]? fromCommandLine, MotusReporterConfig? config, Func<string, string?> envReader)
    {
        if (fromCommandLine is not null)
            return fromCommandLine;

        if (CiEnvironment.IsDetected(envReader) && config?.Ci is { Length: > 0 } ci)
            return ci;

        return config?.Default is { Length: > 0 } defaults ? defaults : Fallback;
    }
}
