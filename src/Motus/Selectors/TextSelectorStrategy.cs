using System.Text.Json;
using Motus.Abstractions;

namespace Motus;

/// <summary>
/// Built-in text selector strategy. Prefix: text=
/// </summary>
/// <remarks>
/// <para>
/// <c>text=Save</c> matches like <c>GetByText("Save")</c>: a case-insensitive substring of the
/// element's text. <c>text="Save"</c>, with the text in double quotes, matches like
/// <c>GetByText("Save", exact: true)</c>: the element's whole text, case-sensitively. Both collapse
/// runs of whitespace and trim before comparing, and both match only the innermost element holding
/// the text, never the ancestors whose text includes it, so an action lands on the element itself.
/// The matching runs through <see cref="TextMatchScript"/>, the same code behind
/// <c>GetByText</c>.
/// </para>
/// <para>
/// The quoted form takes everything between its outer quotes literally, so <c>text=""Hi""</c>
/// matches an element whose text is <c>"Hi"</c> with the quotes. Text that is empty or only
/// whitespace matches nothing, since every element would otherwise hold it.
/// </para>
/// </remarks>
internal sealed class TextSelectorStrategy : ISelectorStrategy, IInPageSelectorGenerator
{
    // Longer text makes a selector that is hard to read and breaks on any copy edit, so the
    // recorder is better served by another strategy.
    private const int MaxGeneratedTextLength = 100;

    public string StrategyName => "text";

    public int Priority => 20;

    public async Task<IReadOnlyList<IElementHandle>> ResolveAsync(
        string selector, IFrame frame, bool pierceShadow = true, CancellationToken ct = default)
    {
        var (text, exact) = Parse(selector);

        var js = $$"""
            (()=>{
                var t={{TextMatchScript.Library}}({{(pierceShadow ? "true" : "false")}});
                var text="{{JsonEncodedText.Encode(text)}}";
                if(!t.norm(text)) return [];
                var matches=t.matcher(text,{{(exact ? "true" : "false")}});
                return t.all().filter(function(el){return t.holdsText(el,matches);});
            })()
            """;

        return await SelectorStrategyHelpers.EvalToHandlesAsync(frame, js, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Generates a text selector that resolves to this element and to no other, or null when
    /// there is none.
    /// </summary>
    /// <remarks>
    /// The element must itself be what a text selector finds: an element whose text sits in a
    /// child gets no selector, since its text resolves to the child. The loose form is preferred
    /// for being easier to read and for surviving a change of case; the quoted form is generated
    /// when other elements hold the same text in another case or inside a longer text, or when the
    /// text itself starts and ends with a double quote and would read as the quoted form.
    /// </remarks>
    public async Task<string?> GenerateSelector(IElementHandle element, CancellationToken ct = default)
        => await element.EvaluateAsync<string?>(GeneratorFunction).ConfigureAwait(false);

    public string GeneratorFunction =>
            $$"""
            function() {
                var el=this;
                if(!el || el.nodeType!==1) return null;
                var t={{TextMatchScript.Library}}(true);
                var text=t.norm(t.isValueButton(el) ? el.value : t.textOf(el));
                if(!text || text.length>{{MaxGeneratedTextLength}}) return null;
                var els=t.all();
                function findsOnlyThis(exact){
                    var matches=t.matcher(text,exact);
                    if(!t.holdsText(el,matches)) return false;
                    for(var i=0;i<els.length;i++){
                        if(els[i]!==el && t.holdsText(els[i],matches)) return false;
                    }
                    return true;
                }
                var readsAsQuoted=text.length>=2 && text[0]==='"' && text[text.length-1]==='"';
                if(!readsAsQuoted && findsOnlyThis(false)) return 'text='+text;
                if(findsOnlyThis(true)) return 'text="'+text+'"';
                return null;
            }
            """;

    public string? ToSelector(string? generated) => generated;

    // The loose and the quoted form of one text read the element the same way; which one is
    // generated depends only on what other elements hold.
    public bool ReadsAlike(string selector, string other)
        => string.Equals(Parse(selector).Text, Parse(other).Text, StringComparison.Ordinal);

    /// <summary>
    /// Splits a <c>text=</c> selector, with or without its prefix, into its text and whether it
    /// is the quoted, exact form.
    /// </summary>
    internal static (string Text, bool Exact) Parse(string selector)
    {
        var raw = selector.StartsWith("text=", StringComparison.Ordinal) ? selector[5..] : selector;
        var exact = raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"';
        return (exact ? raw[1..^1] : raw, exact);
    }
}
