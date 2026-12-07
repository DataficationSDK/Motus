namespace Motus.Cli.Services;

/// <summary>
/// Whether the process is running on a build server.
/// </summary>
internal static class CiEnvironment
{
    /// <summary>
    /// True when <c>CI</c> is set to anything other than an empty value, <c>false</c> or <c>0</c>,
    /// or when <c>TF_BUILD</c> is set. Most build services set <c>CI</c>; Azure Pipelines sets
    /// <c>TF_BUILD</c> instead.
    /// </summary>
    internal static bool IsDetected(Func<string, string?> envReader)
    {
        var ci = envReader("CI")?.Trim();
        if (!string.IsNullOrEmpty(ci)
            && !ci.Equals("false", StringComparison.OrdinalIgnoreCase)
            && ci != "0")
            return true;

        return !string.IsNullOrEmpty(envReader("TF_BUILD"));
    }
}
