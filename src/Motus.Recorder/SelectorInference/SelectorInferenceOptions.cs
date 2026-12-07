namespace Motus.Recorder.SelectorInference;

/// <summary>
/// Configuration for <see cref="SelectorInferenceEngine"/>.
/// </summary>
public sealed class SelectorInferenceOptions
{
    /// <summary>Maximum character length for a generated selector before it is discarded.</summary>
    public int MaxSelectorLength { get; init; } = 200;

    /// <summary>Maximum time allowed for the full inference pipeline per action.</summary>
    public TimeSpan InferenceTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Selector strategy names to try first, in order, such as <c>data-testid</c>, <c>role</c>,
    /// <c>text</c>, <c>css</c> or <c>xpath</c>. Strategies not named follow in their usual order.
    /// A name that matches no registered strategy makes starting the recording fail.
    /// </summary>
    public IReadOnlyList<string>? SelectorPriority { get; init; }
}
