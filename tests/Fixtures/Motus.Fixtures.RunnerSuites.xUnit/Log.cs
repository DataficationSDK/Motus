namespace Motus.Fixtures.RunnerSuites.xUnit;

/// <summary>Writes a line to the file named by MOTUS_RUNNER_SUITES_LOG, when it is set.</summary>
internal static class Log
{
    private static readonly object s_lock = new();

    public static void Write(string line)
    {
        var path = Environment.GetEnvironmentVariable("MOTUS_RUNNER_SUITES_LOG");
        if (string.IsNullOrEmpty(path))
            return;

        lock (s_lock)
            File.AppendAllText(path, line + Environment.NewLine);
    }
}
