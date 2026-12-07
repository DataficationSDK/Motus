using Motus.Abstractions;

namespace Motus.Testing;

/// <summary>
/// What the MSTest and NUnit test base classes give a test's context when the suite does not
/// override their <c>ContextOptions</c>.
/// </summary>
internal static class TestBaseDefaults
{
    /// <summary>
    /// The viewport a test gets when neither the suite nor the configuration names one.
    /// </summary>
    internal static readonly ViewportSize FallbackViewport = new(1024, 768);

    /// <summary>
    /// The default context options, taken from the configuration loaded for this process.
    /// </summary>
    internal static ContextOptions ContextOptions() => ContextOptionsFor(MotusConfigLoader.Config);

    /// <summary>
    /// The viewport from the <c>context</c> section of the configuration when it gives both a width
    /// and a height, and <see cref="FallbackViewport"/> otherwise.
    /// </summary>
    /// <remarks>
    /// The viewport has to be decided here rather than left to the configuration merge, because the
    /// merge fills in only a viewport the options leave empty, and a base class that set its
    /// fallback first would always win over the file. The other context settings are left empty so
    /// that the merge supplies them when the context is created.
    /// </remarks>
    internal static ContextOptions ContextOptionsFor(MotusRootConfig config) => new()
    {
        Viewport = config.Context?.Viewport is { Width: { } width, Height: { } height }
            ? new ViewportSize(width, height)
            : FallbackViewport,
    };
}
