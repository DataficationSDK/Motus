namespace Motus.Abstractions;

/// <summary>
/// One message written to an <see cref="IMotusLogger"/>, as delivered to
/// <see cref="LaunchOptions.LogSink"/>.
/// </summary>
/// <param name="Category">The category the logger was created with, usually the plugin's name.</param>
/// <param name="Level">The severity of the message.</param>
/// <param name="Message">The message text.</param>
/// <param name="Exception">The exception logged with an error, or null.</param>
public sealed record MotusLogEntry(
    string Category,
    MotusLogLevel Level,
    string Message,
    Exception? Exception = null);
