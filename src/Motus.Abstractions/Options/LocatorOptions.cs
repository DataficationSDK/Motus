namespace Motus.Abstractions;

/// <summary>
/// Options for creating a locator.
/// </summary>
public sealed record LocatorOptions
{
    /// <summary>Matches elements containing specified text somewhere inside, possibly in a child element.</summary>
    public string? HasText { get; init; }

    /// <summary>Matches elements that have a descendant matching the inner locator.</summary>
    /// <remarks>
    /// <para>
    /// The inner locator is resolved under each element the way a chained
    /// <see cref="ILocator.Locator(string, LocatorOptions?)"/> call is. A CSS selector is queried
    /// with <c>querySelectorAll</c> under the element, so like any chained selector it may name
    /// ancestors outside the element as long as the match itself is inside it. A selector for
    /// another strategy, including the ones the <c>GetBy</c> methods build, is resolved over the
    /// frame and its matches inside the element are kept. The inner locator's own steps then run
    /// within the element, so <c>page.Locator("button").Nth(1)</c> is the element's second button.
    /// The element never counts as its own descendant, and the inner locator's
    /// <see cref="PierceShadow"/> setting decides whether a descendant inside a shadow root counts.
    /// </para>
    /// <para>
    /// The inner locator must be one Motus created, from the same page and frame as the locator it
    /// filters. Any other throws an <see cref="ArgumentException"/>: when the filter is written for
    /// another page or two different frames, and when the locator is used for a page-level locator
    /// and a frame other than the main one.
    /// </para>
    /// </remarks>
    public ILocator? Has { get; init; }

    /// <summary>Matches elements that do not have a descendant matching the inner locator.</summary>
    /// <remarks>The inner locator is resolved as described for <see cref="Has"/>.</remarks>
    public ILocator? HasNot { get; init; }

    /// <summary>Maximum time in milliseconds to wait for the element.</summary>
    public double? Timeout { get; init; }

    /// <summary>Whether to pierce shadow DOM boundaries when locating elements. Null uses the engine default (true).</summary>
    public bool? PierceShadow { get; init; }
}
