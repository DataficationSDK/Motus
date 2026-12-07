namespace Motus.Abstractions;

/// <summary>
/// Options for launching a browser instance.
/// </summary>
public sealed record LaunchOptions
{
    /// <summary>Whether to run the browser in headless mode.</summary>
    public bool Headless { get; init; } = true;

    /// <summary>The browser distribution channel to use.</summary>
    /// <remarks>
    /// When null, a Chromium build downloaded by <c>motus install</c> is used if there is one, and
    /// otherwise an installed Chrome, Edge or Chromium, in that order. <see cref="BrowserChannel.Chromium"/>
    /// and <see cref="BrowserChannel.Firefox"/> also prefer a <c>motus install</c> download for that
    /// browser. <see cref="BrowserChannel.Chrome"/> and <see cref="BrowserChannel.Edge"/> mean the
    /// installed branded browser only.
    /// </remarks>
    public BrowserChannel? Channel { get; init; }

    /// <summary>
    /// Path to a browser executable to use instead of resolving one from <see cref="Channel"/>, a
    /// <c>motus install</c> download, or the browsers installed on the machine.
    /// </summary>
    public string? ExecutablePath { get; init; }

    /// <summary>Additional command-line arguments to pass to the browser.</summary>
    public IReadOnlyList<string>? Args { get; init; }

    /// <summary>Slows down operations by the specified number of milliseconds.</summary>
    public int SlowMo { get; init; }

    /// <summary>Maximum time in milliseconds to wait for the browser to start.</summary>
    public int Timeout { get; init; } = 30_000;

    /// <summary>Path to a user data directory for the browser profile.</summary>
    public string? UserDataDir { get; init; }

    /// <summary>
    /// Whether the browser is closed when this process is interrupted, which means SIGINT on Unix
    /// and Ctrl+C on Windows.
    /// </summary>
    public bool HandleSIGINT { get; init; } = true;

    /// <summary>
    /// Whether the browser is closed when this process is asked to end, which means SIGTERM or
    /// SIGHUP. Unix only, since Windows has neither signal.
    /// </summary>
    public bool HandleSIGTERM { get; init; } = true;

    /// <summary>If specified, default arguments that should be filtered out.</summary>
    public IReadOnlyList<string>? IgnoreDefaultArgs { get; init; }

    /// <summary>Path to a folder for browser downloads.</summary>
    public string? DownloadsPath { get; init; }

    /// <summary>Manually registered plugins to load into each browser context.</summary>
    public IReadOnlyList<IPlugin>? Plugins { get; init; }

    /// <summary>Accessibility audit hook configuration. Disabled by default.</summary>
    public AccessibilityOptions? Accessibility { get; init; }

    /// <summary>Performance metrics collector configuration. Disabled by default.</summary>
    public PerformanceOptions? Performance { get; init; }

    /// <summary>Code coverage collector configuration. Disabled by default.</summary>
    public CoverageOptions? Coverage { get; init; }

    /// <summary>
    /// Protocol log configuration. Disabled by default, unless the <c>MOTUS_PROTOCOL_LOG</c>
    /// environment variable names a destination.
    /// </summary>
    public ProtocolLogOptions? ProtocolLog { get; init; }

    /// <summary>
    /// Receives every message written to a logger from <see cref="IPluginContext.CreateLogger"/>,
    /// by plugins and by the engine. When null, warnings and errors are written to the standard
    /// error stream, one line each with their category, and informational messages are dropped.
    /// </summary>
    /// <remarks>
    /// Called on the thread that logged the message, which may be any thread. An exception it
    /// throws is ignored, so that logging can never fail the code that logged.
    /// </remarks>
    public Action<MotusLogEntry>? LogSink { get; init; }
}
