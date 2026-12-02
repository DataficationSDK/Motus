namespace Motus;

/// <summary>
/// The page-side text matching shared by the <c>text=</c> selector and the <c>GetBy*</c>
/// locator factories, so the two can never disagree about which element holds a text.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Library"/> is a JavaScript function expression. Called with a flag that says
/// whether to reach into open shadow roots, it returns an object of helpers:
/// </para>
/// <list type="bullet">
/// <item><c>norm(s)</c> collapses runs of whitespace to one space and trims.</item>
/// <item><c>textOf(node)</c> is the node's text without script, style, noscript and template
/// content, and with the text of its shadow root when piercing.</item>
/// <item><c>all()</c> is every element in the document in document order, each shadow root's
/// elements following its host when piercing.</item>
/// <item><c>isValueButton(el)</c> is true for an input of type button, submit or reset.</item>
/// <item><c>matcher(text, exact)</c> returns a predicate over strings: a case-insensitive
/// substring match, or with <c>exact</c> a case-sensitive match of the whole string, both after
/// <c>norm</c>.</item>
/// <item><c>holdsText(el, matches)</c> is true when the element is the innermost one whose text
/// satisfies the predicate: its own text does, and no child's text does. A value button is
/// matched by its value. Anything in the document head never matches.</item>
/// </list>
/// <para>
/// <c>textOf</c> caches per node, so each evaluation makes a fresh object rather than reusing
/// one across page changes.
/// </para>
/// </remarks>
internal static class TextMatchScript
{
    internal const string Library = """
        (function(pierce){
            var SKIP={SCRIPT:1,STYLE:1,NOSCRIPT:1,TEMPLATE:1};
            function norm(s){return String(s).replace(/\s+/g,' ').trim();}
            var cache=new Map();
            function textOf(node){
                if(cache.has(node)) return cache.get(node);
                var s='';
                for(var c=node.firstChild;c;c=c.nextSibling){
                    if(c.nodeType===3) s+=c.nodeValue;
                    else if(c.nodeType===1 && !SKIP[c.nodeName]) s+=textOf(c);
                }
                if(pierce && node.shadowRoot) s+=textOf(node.shadowRoot);
                cache.set(node,s);
                return s;
            }
            function all(){
                var out=[];
                (function collect(root){
                    var els=root.querySelectorAll('*');
                    for(var i=0;i<els.length;i++){
                        out.push(els[i]);
                        if(pierce && els[i].shadowRoot) collect(els[i].shadowRoot);
                    }
                })(document);
                return out;
            }
            function isValueButton(el){
                if(el.nodeName!=='INPUT') return false;
                var t=(el.getAttribute('type')||'').toLowerCase();
                return t==='button'||t==='submit'||t==='reset';
            }
            function matcher(text,exact){
                var want=norm(text);
                var wantLower=want.toLowerCase();
                return function(s){
                    if(s==null) return false;
                    s=norm(s);
                    return exact ? s===want : s.toLowerCase().indexOf(wantLower)!==-1;
                };
            }
            function holdsText(el,matches){
                if(SKIP[el.nodeName] || (document.head && document.head.contains(el))) return false;
                if(isValueButton(el)) return matches(el.value);
                if(!matches(textOf(el))) return false;
                var kids=Array.from(el.children);
                if(pierce && el.shadowRoot) kids=kids.concat(Array.from(el.shadowRoot.children));
                for(var i=0;i<kids.length;i++){
                    if(!SKIP[kids[i].nodeName] && matches(textOf(kids[i]))) return false;
                }
                return true;
            }
            return {norm:norm,textOf:textOf,all:all,isValueButton:isValueButton,matcher:matcher,holdsText:holdsText};
        })
        """;
}
