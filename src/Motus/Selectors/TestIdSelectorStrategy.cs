using System.Text.Json;
using Motus.Abstractions;

namespace Motus;

/// <summary>
/// Built-in data-testid selector strategy. Prefix: data-testid=
/// </summary>
internal sealed class TestIdSelectorStrategy : ISelectorStrategy, IInPageSelectorGenerator
{
    private readonly string _attributeName;

    internal TestIdSelectorStrategy(string attributeName = "data-testid")
    {
        _attributeName = attributeName;
    }

    public string StrategyName => _attributeName;

    public int Priority => 40;

    public async Task<IReadOnlyList<IElementHandle>> ResolveAsync(
        string selector, IFrame frame, bool pierceShadow = true, CancellationToken ct = default)
    {
        var escapedAttr = JsonEncodedText.Encode(_attributeName).ToString();
        var prefix = _attributeName + "=";
        var selectorValue = selector.StartsWith(prefix, StringComparison.Ordinal) ? selector[prefix.Length..] : selector;
        var escapedVal = JsonEncodedText.Encode(selectorValue).ToString();
        var cssSelector = $"""[{escapedAttr}="{escapedVal}"]""";

        var js = pierceShadow
            ? $$"""
                (()=>{
                    function queryShadow(root,sel){
                        var results=Array.from(root.querySelectorAll(sel));
                        var all=root.querySelectorAll('*');
                        for(var i=0;i<all.length;i++){
                            var sr=all[i].shadowRoot;
                            if(sr) results=results.concat(queryShadow(sr,sel));
                        }
                        return results;
                    }
                    return queryShadow(document,'{{cssSelector}}');
                })()
                """
            : $"""Array.from(document.querySelectorAll('{cssSelector}'))""";

        return await SelectorStrategyHelpers.EvalToHandlesAsync(frame, js, ct).ConfigureAwait(false);
    }

    public async Task<string?> GenerateSelector(IElementHandle element, CancellationToken ct = default)
        => ToSelector(await element.GetAttributeAsync(_attributeName, ct).ConfigureAwait(false));

    // Reads the attribute the same way GetAttributeAsync does.
    public string GeneratorFunction =>
        $$"""function() { return this.getAttribute("{{JsonEncodedText.Encode(_attributeName)}}"); }""";

    public string? ToSelector(string? value)
        => value is not null ? $"{_attributeName}={value}" : null;
}
