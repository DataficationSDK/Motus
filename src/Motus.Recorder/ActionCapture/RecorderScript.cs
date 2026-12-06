using System.Text;
using System.Text.Json;
using Motus.Abstractions;

namespace Motus.Recorder.ActionCapture;

/// <summary>
/// Contains the JavaScript injection script that captures DOM events
/// and reports them to C# via the recorder binding.
/// </summary>
internal static class RecorderScript
{
    /// <summary>
    /// The JS source to inject via Page.addScriptToEvaluateOnNewDocument.
    /// Captures click, input, keydown, change, scroll, and blur events.
    /// </summary>
    /// <remarks>
    /// Each strategy that builds its selector in the page also runs on the event's target inside
    /// the listener, before the page's own handlers see the event. The results are kept with the
    /// target for <c>__motus_get_target_selectors__</c> to hand to selector inference, which
    /// otherwise reads the element only after those handlers have run.
    /// </remarks>
    internal static string GetSource(string bindingName, IReadOnlyList<ISelectorStrategy>? strategies = null) => $$"""
    (() => {
        if (window.__motus_recorder_installed__) return;
        window.__motus_recorder_installed__ = true;

        const binding = window['{{bindingName}}'];
        if (!binding) return;

        const generators = [{{GeneratorsSource(strategies)}}];

        // A target is kept once for each state it is seen in, so an element that changes between
        // two events gets a fresh id holding what the strategies made of it at the second one.
        const targetMap = new Map();
        const latestId = new WeakMap();
        let targetSeq = 0;

        function generateSelectors(el) {
            const out = {};
            for (const [name, fn] of generators) {
                try {
                    const v = fn.call(el);
                    out[name] = v == null ? null : String(v);
                } catch {
                    out[name] = null;
                }
            }
            return out;
        }

        function captureTarget(el) {
            const selectors = el && el.nodeType === 1 ? generateSelectors(el) : {};
            const key = JSON.stringify(selectors);
            const existing = latestId.get(el);
            if (existing !== undefined && targetMap.get(existing).key === key) return existing;
            const id = ++targetSeq;
            targetMap.set(id, { el, selectors, key });
            if (el && typeof el === 'object') latestId.set(el, id);
            return id;
        }

        // A click begins at pointerdown, and a checkbox or radio changes at its click, so the
        // target is read there, before page handlers on those events, and the mousedown or change
        // that follows on the same element takes that reading.
        let early = null;

        function captureEarly(el) {
            early = { el, id: captureTarget(el) };
        }

        function takeCapture(el) {
            const pending = early;
            early = null;
            return pending && pending.el === el ? pending.id : captureTarget(el);
        }

        window.__motus_get_target__ = (id) => {
            const entry = targetMap.get(id);
            return entry ? entry.el : null;
        };

        window.__motus_get_target_selectors__ = (id) => {
            const entry = targetMap.get(id);
            return entry ? entry.selectors : null;
        };

        function getModifiers(e) {
            return (e.altKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.metaKey ? 4 : 0) | (e.shiftKey ? 8 : 0);
        }

        function getElementInfo(el) {
            if (!el || !el.tagName) return {};
            const info = { tagName: el.tagName };
            if (el.type) info.inputType = el.type;
            return info;
        }

        document.addEventListener('pointerdown', (e) => {
            captureEarly(e.target);
        }, true);

        document.addEventListener('click', (e) => {
            const t = e.target;
            if (t && t.tagName === 'INPUT' && (t.type === 'checkbox' || t.type === 'radio'))
                captureEarly(t);
        }, true);

        document.addEventListener('mousedown', (e) => {
            binding(JSON.stringify({
                type: 'mousedown',
                timestamp: Date.now(),
                x: e.clientX,
                y: e.clientY,
                button: e.button === 0 ? 'left' : e.button === 1 ? 'middle' : 'right',
                clickCount: e.detail,
                modifiers: getModifiers(e),
                targetId: takeCapture(e.target),
                pageUrl: location.href,
                ...getElementInfo(e.target)
            }));
        }, true);

        document.addEventListener('mouseup', (e) => {
            binding(JSON.stringify({
                type: 'mouseup',
                timestamp: Date.now(),
                x: e.clientX,
                y: e.clientY,
                button: e.button === 0 ? 'left' : e.button === 1 ? 'middle' : 'right',
                modifiers: getModifiers(e),
                pageUrl: location.href,
                ...getElementInfo(e.target)
            }));
        }, true);

        document.addEventListener('input', (e) => {
            binding(JSON.stringify({
                type: 'input',
                timestamp: Date.now(),
                x: e.target.getBoundingClientRect?.()?.x,
                y: e.target.getBoundingClientRect?.()?.y,
                value: e.target.value ?? '',
                targetId: captureTarget(e.target),
                pageUrl: location.href,
                ...getElementInfo(e.target)
            }));
        }, true);

        document.addEventListener('keydown', (e) => {
            binding(JSON.stringify({
                type: 'keydown',
                timestamp: Date.now(),
                key: e.key,
                code: e.code,
                modifiers: getModifiers(e),
                pageUrl: location.href,
                ...getElementInfo(e.target)
            }));
        }, true);

        document.addEventListener('change', (e) => {
            const payload = {
                type: 'change',
                timestamp: Date.now(),
                x: e.target.getBoundingClientRect?.()?.x,
                y: e.target.getBoundingClientRect?.()?.y,
                targetId: takeCapture(e.target),
                pageUrl: location.href,
                ...getElementInfo(e.target)
            };

            if (e.target.tagName === 'SELECT') {
                payload.selectedValues = Array.from(e.target.selectedOptions).map(o => o.value);
            } else if (e.target.type === 'checkbox' || e.target.type === 'radio') {
                payload.checked = e.target.checked;
            }

            binding(JSON.stringify(payload));
        }, true);

        let lastMouseX = 0, lastMouseY = 0;
        document.addEventListener('mousemove', (e) => {
            lastMouseX = e.clientX;
            lastMouseY = e.clientY;
        }, true);

        let scrollDeltaX = 0, scrollDeltaY = 0;
        let scrollMouseX = 0, scrollMouseY = 0;
        let scrollTimeout;
        document.addEventListener('wheel', (e) => {
            scrollDeltaX += e.deltaX;
            scrollDeltaY += e.deltaY;
            scrollMouseX = e.clientX;
            scrollMouseY = e.clientY;
            clearTimeout(scrollTimeout);
            scrollTimeout = setTimeout(() => {
                binding(JSON.stringify({
                    type: 'scroll',
                    timestamp: Date.now(),
                    scrollX: scrollDeltaX,
                    scrollY: scrollDeltaY,
                    mouseX: scrollMouseX,
                    mouseY: scrollMouseY,
                    pageUrl: location.href
                }));
                scrollDeltaX = 0;
                scrollDeltaY = 0;
            }, 50);
        }, true);

        document.addEventListener('blur', (e) => {
            binding(JSON.stringify({
                type: 'blur',
                timestamp: Date.now(),
                pageUrl: location.href,
                ...getElementInfo(e.target)
            }));
        }, true);
    })();
    """;

    // Each entry pairs a strategy's name with its generator function, as a JS array literal.
    private static string GeneratorsSource(IReadOnlyList<ISelectorStrategy>? strategies)
    {
        var sb = new StringBuilder();
        foreach (var strategy in strategies ?? [])
        {
            if (strategy is not IInPageSelectorGenerator generator)
                continue;

            sb.Append("\n            [\"")
              .Append(JsonEncodedText.Encode(strategy.StrategyName))
              .Append("\", ")
              .Append(generator.GeneratorFunction)
              .Append("],");
        }
        return sb.ToString();
    }
}
