namespace Motus;

/// <summary>
/// A built-in selector strategy that builds its selector in the page, with one JavaScript function
/// of the element, and so can build it at any moment the page is running script.
/// </summary>
/// <remarks>
/// The recorder runs <see cref="GeneratorFunction"/> inside the page's own event listener, in the
/// capture phase, before the page's handlers can relabel, restyle or move the element. A selector
/// built later, from the element as those handlers left it, describes a page that a replay never
/// sees. <see cref="Abstractions.ISelectorStrategy.GenerateSelector"/> runs the same function, so
/// both moments read the element the same way and their results can be compared.
/// </remarks>
internal interface IInPageSelectorGenerator
{
    /// <summary>
    /// A JavaScript function expression called with <c>this</c> set to the element. It returns a
    /// string for <see cref="ToSelector"/> to finish, or null when the strategy has no selector
    /// for the element. It must not change the page.
    /// </summary>
    string GeneratorFunction { get; }

    /// <summary>
    /// Turns what <see cref="GeneratorFunction"/> returned into the strategy's selector.
    /// </summary>
    string? ToSelector(string? generated);
}
