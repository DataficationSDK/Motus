using Motus.Abstractions;

namespace Motus;

/// <summary>
/// The logger handed out by <see cref="IPluginContext.CreateLogger"/>. Each message goes to
/// <see cref="LaunchOptions.LogSink"/> when one is set; otherwise warnings and errors are written
/// to the standard error stream and informational messages are dropped.
/// </summary>
internal sealed class MotusLogger : IMotusLogger
{
    private readonly string _category;
    private readonly Action<MotusLogEntry>? _sink;

    internal MotusLogger(string category, Action<MotusLogEntry>? sink)
    {
        _category = category;
        _sink = sink;
    }

    public void Log(string message) => Write(MotusLogLevel.Information, message, null);

    public void LogWarning(string message) => Write(MotusLogLevel.Warning, message, null);

    public void LogError(string message, Exception? exception = null) => Write(MotusLogLevel.Error, message, exception);

    private void Write(MotusLogLevel level, string message, Exception? exception)
    {
        try
        {
            if (_sink is not null)
            {
                _sink(new MotusLogEntry(_category, level, message, exception));
                return;
            }

            if (level == MotusLogLevel.Information)
                return;

            Console.Error.WriteLine(Format(_category, level, message, exception));
        }
        catch
        {
            // Logging is how failures get reported, so it must never become one: a sink that
            // throws, or a standard error stream that has gone away, costs the message and
            // nothing else.
        }
    }

    /// <summary>
    /// One line for the standard error stream, such as
    /// <c>[motus] warning motus.coverage: Code coverage requires CDP.</c> An exception adds its
    /// type and message to the same line; its stack trace is left out to keep the line whole.
    /// </summary>
    internal static string Format(string category, MotusLogLevel level, string message, Exception? exception)
    {
        var label = level switch
        {
            MotusLogLevel.Error => "error",
            MotusLogLevel.Warning => "warning",
            _ => "info",
        };
        var line = $"[motus] {label} {category}: {message}";
        return exception is null ? line : $"{line} ({exception.GetType().Name}: {exception.Message})";
    }
}
