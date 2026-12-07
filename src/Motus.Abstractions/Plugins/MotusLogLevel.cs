namespace Motus.Abstractions;

/// <summary>
/// The severity of a <see cref="MotusLogEntry"/>.
/// </summary>
public enum MotusLogLevel
{
    /// <summary>An informational message, written by <see cref="IMotusLogger.Log"/>.</summary>
    Information,

    /// <summary>A warning, written by <see cref="IMotusLogger.LogWarning"/>.</summary>
    Warning,

    /// <summary>An error, written by <see cref="IMotusLogger.LogError"/>.</summary>
    Error,
}
