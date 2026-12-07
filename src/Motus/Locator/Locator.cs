using System.Text.Json;
using Motus.Abstractions;

namespace Motus;

internal sealed class Locator : ILocator
{
    private readonly Page _page;

    // The selector the chain starts from, resolved through its selector strategy. Everything
    // written after it is a step in _steps.
    private readonly string _selector;
    private readonly bool _basePierceShadow;

    // What was chained onto the base selector, in the order it was written. Each step applies to
    // the matches the steps before it produced, so an index or a filter keeps its place in the chain.
    private readonly ChainStep[] _steps;

    private readonly double? _defaultTimeout;

    // The shadow-piercing setting the next chained query inherits when its own options leave it unset.
    private readonly bool _pierceShadow;

    // The frame this locator resolves inside. Null means the page default, which is the main
    // frame's context in practice but is left unresolved so page-level locators keep sending no
    // explicit context id, exactly as they always have.
    private readonly Frame? _frameRoot;

    // Built on first use: the in-page function that runs the steps after any leading index, which
    // stays the same for every resolve of this locator.
    private StepsProgram? _stepsProgram;

    internal Locator(Page page, string selector, LocatorOptions? options = null)
    {
        _page = page;
        _selector = selector;
        // The configured timeout stands in for one the locator was not given, and every locator
        // chained from this one inherits it along with the rest of its defaults.
        _defaultTimeout = options?.Timeout ?? MotusConfigLoader.Config.Locator?.Timeout;
        _basePierceShadow = options?.PierceShadow ?? true;
        _pierceShadow = _basePierceShadow;
        _steps = FilterStep.From(options) is { } filter ? [filter] : [];
        ThrowIfFilterLooksElsewhere(_steps, resolving: false);
    }

    internal Locator(Frame frame, string selector, LocatorOptions? options = null)
        : this((Page)frame.Page, selector, options)
    {
        _frameRoot = frame;
        ThrowIfFilterLooksElsewhere(_steps, resolving: false);
    }

    private Locator(Locator source, ChainStep[] steps, double? defaultTimeout, bool pierceShadow, bool basePierceShadow)
    {
        _page = source._page;
        _frameRoot = source._frameRoot;
        _selector = source._selector;
        _basePierceShadow = basePierceShadow;
        _steps = steps;
        _defaultTimeout = defaultTimeout;
        _pierceShadow = pierceShadow;
    }

    // --- Chain Steps ---

    private abstract record ChainStep
    {
        // How the step reads when the chain is described in a message, in the form it was written.
        public abstract string Describe();
    }

    // A CSS query run under each match, with its own shadow-piercing setting. Strategy is set when
    // the selector was written for another strategy, which a chained query cannot run; the step
    // then keeps the selector as written and resolving the locator refuses it.
    private sealed record DescendantStep(string Selector, bool PierceShadow, string? Strategy = null) : ChainStep
    {
        public override string Describe() => $".Locator(\"{Selector}\")";
    }

    // A walk of the given number of levels up from each match through parentElement.
    private sealed record ParentStep(int Levels) : ChainStep
    {
        public override string Describe() =>
            $".Locator(\"{string.Join("/", Enumerable.Repeat("..", Levels))}\")";
    }

    // Keeps the match at the index, where -1 is the last one.
    private sealed record IndexStep(int Index) : ChainStep
    {
        public override string Describe() => Index switch
        {
            0 => ".First",
            -1 => ".Last",
            _ => $".Nth({Index})",
        };
    }

    // Keeps the matches whose text contains HasText, that have a descendant Has matches, and that
    // have no descendant HasNot matches. Has and HasNot are resolved under each match the way a
    // chained Locator call is, so their own steps, an index included, count within that match.
    private sealed record FilterStep(string? HasText, Locator? Has, Locator? HasNot) : ChainStep
    {
        public static FilterStep? From(LocatorOptions? options) =>
            options is not null && (options.HasText is not null || options.Has is not null || options.HasNot is not null)
                ? new FilterStep(
                    options.HasText,
                    Inner(options.Has, nameof(LocatorOptions.Has)),
                    Inner(options.HasNot, nameof(LocatorOptions.HasNot)))
                : null;

        // Only a locator Motus built carries a chain that can be resolved under another locator's
        // matches.
        private static Locator? Inner(ILocator? locator, string option) => locator switch
        {
            null => null,
            Locator inner => inner,
            _ => throw new ArgumentException(
                $"LocatorOptions.{option} takes a locator created by Motus, but was given a {locator.GetType().FullName}.",
                "options"),
        };

        public override string Describe()
        {
            var parts = new List<string>(3);
            if (HasText is not null)
                parts.Add($"HasText = \"{HasText}\"");
            if (Has is not null)
                parts.Add($"Has = {Has.ChainDescription}");
            if (HasNot is not null)
                parts.Add($"HasNot = {HasNot.ChainDescription}");
            return $".Filter({string.Join(", ", parts)})";
        }
    }

    // The in-page function that runs a locator's steps, and the Has and HasNot locators whose base
    // selector is resolved over the frame before each call, in the order the function reads them.
    private sealed record StepsProgram(string Function, Locator[] FrameBases);

    // A Has or HasNot locator is resolved under this locator's matches, so it has to come from the
    // same page and look in the same frame. Another page, or two different frames, are known when
    // the filter is written. A page-level locator and one built from the main frame look in the
    // same frame, and which frame is the main one is only settled when the locator resolves, so
    // that comparison waits until then.
    private void ThrowIfFilterLooksElsewhere(IEnumerable<ChainStep> steps, bool resolving)
    {
        foreach (var step in steps)
        {
            if (step is not FilterStep filter)
                continue;
            ThrowIfLooksElsewhere(filter.Has, nameof(LocatorOptions.Has));
            ThrowIfLooksElsewhere(filter.HasNot, nameof(LocatorOptions.HasNot));
        }

        void ThrowIfLooksElsewhere(Locator? inner, string option)
        {
            if (inner is null)
                return;

            if (!ReferenceEquals(inner._page, _page))
                throw new ArgumentException(
                    $"LocatorOptions.{option} takes a locator from the same page as the locator it filters, " +
                    $"but {inner.ChainDescription} belongs to another page.",
                    "options");

            if (ReferenceEquals(inner._frameRoot, _frameRoot))
                return;

            if (inner._frameRoot is null || _frameRoot is null)
            {
                if (!resolving)
                    return;
                var mainFrame = _page.GetFrameForSelectors();
                if (ReferenceEquals(inner._frameRoot ?? mainFrame, _frameRoot ?? mainFrame))
                    return;
            }

            throw new ArgumentException(
                $"LocatorOptions.{option} takes a locator from the same frame as the locator it filters, " +
                $"but {inner.ChainDescription} looks in another frame.",
                "options");
        }
    }

    // The chain as it was written, base included, for describing a Has or HasNot locator.
    private string ChainDescription =>
        _steps.Length == 0 ? $"Locator(\"{_selector}\")" : DescribePrefix(_steps.Length);

    private Locator Append(ChainStep step, LocatorOptions? options = null) =>
        Append([step], options);

    private Locator Append(IReadOnlyList<ChainStep> added, LocatorOptions? options)
    {
        var steps = new List<ChainStep>(_steps.Length + added.Count);
        steps.AddRange(_steps);
        foreach (var step in added)
        {
            // Consecutive walks up are one walk, which de-duplicates the same way and costs one hop.
            if (step is ParentStep parent && steps.Count > 0 && steps[^1] is ParentStep previous)
                steps[^1] = new ParentStep(previous.Levels + parent.Levels);
            else
                steps.Add(step);
        }

        return new Locator(this, [.. steps],
            options?.Timeout ?? _defaultTimeout,
            options?.PierceShadow ?? _pierceShadow,
            _basePierceShadow);
    }

    // The chain as it was written, for messages. A locator with nothing chained reads as its
    // selector alone, as it always has.
    internal string Description => _steps.Length == 0 ? _selector : DescribePrefix(_steps.Length);

    // The base and the first stepCount steps.
    private string DescribePrefix(int stepCount)
    {
        if (stepCount <= 0)
            return _selector;

        var sb = new System.Text.StringBuilder($"Locator(\"{_selector}\")");
        for (var i = 0; i < stepCount; i++)
            sb.Append(_steps[i].Describe());
        return sb.ToString();
    }

    // The frame this locator resolves against, falling back to the page's main frame.
    private IFrame ResolutionFrame => _frameRoot ?? _page.GetFrameForSelectors();

    // Whether the locator is rooted at a frame inside the page, rather than at the page or its main
    // frame. Only such a frame has a viewport of its own, so only its elements need measuring in
    // the page's coordinate space. A main-frame root is measured the way a page-level locator is,
    // which also keeps it off the Chromium-only box model command.
    private bool IsRootedInChildFrame =>
        _frameRoot is not null && !ReferenceEquals(_frameRoot, _page.GetFrameForSelectors());

    // The session that owns this locator's frame. Always the page session while every frame
    // renders in the page's process, but looked up so that stops being an assumption.
    private IMotusSession Session => _page.SessionFor(_frameRoot);

    // --- Internal Properties for Assertions ---

    internal string Selector => _selector;

    // The URL failure messages should name: the frame's own URL for a frame-rooted locator,
    // the page's otherwise.
    internal string ContextUrl =>
        _frameRoot is { Url.Length: > 0 } frame ? frame.Url : _page.Url;

    internal async Task<bool> IsEmptyAsync(CancellationToken ct)
    {
        var objectId = await ResolveObjectIdCoreAsync(ct).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId,
            """
            function() {
                var tag = this.tagName.toLowerCase();
                if (tag === 'input' || tag === 'textarea' || tag === 'select')
                    return this.value === '';
                return this.textContent.trim() === '';
            }
            """, null, ct).ConfigureAwait(false);
    }

    internal async Task<string?> GetComputedStyleAsync(string property, CancellationToken ct)
    {
        var objectId = await ResolveObjectIdCoreAsync(ct).ConfigureAwait(false);
        return await EvalOnElementAsync<string?>(objectId,
            "function(prop) { return window.getComputedStyle(this).getPropertyValue(prop); }",
            [new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(property))], ct).ConfigureAwait(false);
    }

    internal async Task<bool> HasClassAsync(string className, CancellationToken ct)
    {
        var objectId = await ResolveObjectIdCoreAsync(ct).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId,
            "function(cls) { return this.classList.contains(cls); }",
            [new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(className))], ct).ConfigureAwait(false);
    }

    // --- Accessibility Queries for Assertions ---

    private volatile bool _accessibilityEnabled;

    internal async Task<string?> GetAccessibilityNameAsync(CancellationToken ct)
    {
        var node = await QuerySingleAXNodeAsync(ct).ConfigureAwait(false);
        return node?.Name?.Value?.GetString();
    }

    internal async Task<string?> GetAccessibilityRoleAsync(CancellationToken ct)
    {
        var node = await QuerySingleAXNodeAsync(ct).ConfigureAwait(false);
        return node?.Role?.Value?.GetString();
    }

    private async Task<AccessibilityAXNodeSimple?> QuerySingleAXNodeAsync(CancellationToken ct)
    {
        // Checked before resolving, so an element that has not rendered yet does not hold the
        // assertion polling until its timeout for an answer it could never give.
        CapabilityGuard.RequireAccessibilityTree(Session, "ToHaveAccessibleNameAsync and ToHaveRoleAsync");

        var objectId = await ResolveObjectIdCoreAsync(ct).ConfigureAwait(false);

        if (!_accessibilityEnabled)
        {
            await Session.SendAsync(
                "Accessibility.enable",
                CdpJsonContext.Default.AccessibilityEnableResult,
                ct).ConfigureAwait(false);
            _accessibilityEnabled = true;
        }

        var result = await Session.SendAsync(
            "Accessibility.queryAXTree",
            new AccessibilityQueryAXTreeParams(
                ObjectId: objectId,
                AccessibleName: null,
                Role: null),
            CdpJsonContext.Default.AccessibilityQueryAXTreeParams,
            CdpJsonContext.Default.AccessibilityQueryAXTreeResult,
            ct).ConfigureAwait(false);

        return result.Nodes.FirstOrDefault(n => !n.Ignored);
    }

    // --- Timeout Helper ---

    // The timeout an action runs under: the one given to the call, else the locator's, else the
    // default. An action that waits passes it on as well, so a timeout reports what it ran with.
    private TimeSpan ActionTimeout(double? methodTimeout) =>
        TimeSpan.FromMilliseconds(methodTimeout ?? _defaultTimeout ?? ActionabilityChecker.DefaultTimeoutMs);

    private CancellationTokenSource BuildActionCts(double? methodTimeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_page.PageLifetimeToken);
        cts.CancelAfter(ActionTimeout(methodTimeout));
        return cts;
    }

    // --- Prefix Parser ---

    internal static (string prefix, string expression) ParsePrefix(string selector)
    {
        var span = selector.AsSpan();
        var eqIdx = span.IndexOf('=');

        if (eqIdx < 0)
            return ("css", selector);

        var candidate = span[..eqIdx];

        // If the candidate prefix contains CSS structural chars, treat entire string as CSS
        foreach (var ch in candidate)
        {
            if (ch is ' ' or '[' or ']' or '.' or '#' or '>' or '~' or '+' or ':' or ',')
                return ("css", selector);
        }

        return (candidate.ToString(), span[(eqIdx + 1)..].ToString());
    }

    // --- Core Resolution ---

    // What a locator resolves to. When nothing matched, EmptiedAtStep says where the chain ran out
    // (-1 for the base selector, otherwise an index into _steps) and InputCount how many matches
    // went into that step, which is what the not-found message reports.
    private readonly record struct Resolution(
        IReadOnlyList<IElementHandle> Handles,
        int EmptiedAtStep,
        int InputCount);

    // The single-element path: the first of the matches that the count, the texts and the handles
    // also see.
    private async Task<string> ResolveObjectIdCoreAsync(CancellationToken ct)
    {
        var resolution = await ResolveAsync(ct).ConfigureAwait(false);
        if (resolution.Handles.Count == 0)
            throw BuildNotFound(resolution);
        return ((ElementHandle)resolution.Handles[0]).ObjectId;
    }

    private async Task<IReadOnlyList<IElementHandle>> ResolveAllHandlesAsync(CancellationToken ct)
        => (await ResolveAsync(ct).ConfigureAwait(false)).Handles;

    // Resolves the base selector through its strategy, then applies each step to the matches the
    // steps before it produced, in the order they were written. Every read of the locator comes
    // through here, so an action, a count and an assertion always agree on what it matches.
    //
    // An index written straight after the base selector needs nothing from the page and is applied
    // here. Everything after that runs in a single call in the page over all the matches at once:
    // a chain costs the same two round trips whatever its length and however many elements each
    // step matches, and an element reached from two parents is recognised as the same node, which
    // comparing remote object ids cannot do because each query hands out ids of its own.
    private async Task<Resolution> ResolveAsync(CancellationToken ct)
    {
        ThrowIfChainedSelectorIsNotCss();
        ThrowIfFilterCannotResolve();

        var (prefix, expression) = ParsePrefix(_selector);
        var registry = _page.ContextInternal.SelectorStrategies;

        if (!registry.TryGetStrategy(prefix, out var strategy))
            throw new InvalidOperationException($"No selector strategy registered for prefix: {prefix}");

        // A frame that renders in its own process is announced before it can be talked to, so a
        // locator built the moment it appears would otherwise fail for being early.
        await _page.WhenFrameReadyAsync(_frameRoot).ConfigureAwait(false);

        var handles = await strategy!.ResolveAsync(expression, ResolutionFrame, _basePierceShadow, ct).ConfigureAwait(false);
        if (handles.Count == 0)
            return new Resolution(handles, EmptiedAtStep: -1, InputCount: 0);

        var step = 0;
        while (step < _steps.Length && _steps[step] is IndexStep index)
        {
            var picked = PickIndex(handles, index.Index);
            if (picked is null)
                return new Resolution([], step, handles.Count);
            handles = [picked];
            step++;
        }

        if (step == _steps.Length)
            return new Resolution(handles, EmptiedAtStep: -1, InputCount: 0);

        return await RunStepsInPageAsync(handles, step, ct).ConfigureAwait(false);
    }

    // Only CSS can be chained. Sent to the page, a selector written for another strategy fails to
    // parse on every poll, and that failure reads as an element that is not there yet: an action
    // retries it until its timeout and a wait for a hidden element takes it for absence. So it is
    // refused here, before anything is sent, with an exception no retry loop catches.
    private void ThrowIfChainedSelectorIsNotCss()
    {
        foreach (var step in _steps)
        {
            if (step is not DescendantStep { Strategy: { } strategy } query)
                continue;

            var message =
                $"A chained locator takes a CSS selector, but '{query.Selector}' in {Description} is a '{strategy}' selector.";
            if (strategy == "text")
                message += " To match by text under another locator, chain a CSS selector and pass LocatorOptions.HasText.";

            throw new NotSupportedException(message);
        }
    }

    // A Has or HasNot locator resolves as part of this one, so it is held to the same rules, and to
    // looking in this locator's frame, before anything is sent. Its own filters are held to them in
    // turn.
    private void ThrowIfFilterCannotResolve()
    {
        ThrowIfFilterLooksElsewhere(_steps, resolving: true);
        foreach (var step in _steps)
        {
            if (step is not FilterStep filter)
                continue;
            foreach (var inner in new[] { filter.Has, filter.HasNot })
            {
                if (inner is null)
                    continue;
                inner.ThrowIfChainedSelectorIsNotCss();
                inner.ThrowIfFilterCannotResolve();
            }
        }
    }

    // Resolves the base selector of a Has or HasNot locator over the whole frame, as every strategy
    // other than CSS has to: none of them can start from an element. The in-page steps then take
    // the matches that lie under each element as that element's starting set.
    private async Task<IReadOnlyList<IElementHandle>> ResolveFrameBaseAsync(Locator inner, CancellationToken ct)
    {
        var (prefix, expression) = ParsePrefix(inner._selector);
        if (!_page.ContextInternal.SelectorStrategies.TryGetStrategy(prefix, out var strategy))
            throw new InvalidOperationException($"No selector strategy registered for prefix: {prefix}");

        return await strategy!.ResolveAsync(expression, ResolutionFrame, inner._basePierceShadow, ct).ConfigureAwait(false);
    }

    // -1 is the last match. Any other index outside the list matches nothing.
    private static IElementHandle? PickIndex(IReadOnlyList<IElementHandle> handles, int index)
    {
        if (index == -1)
            return handles[^1];
        return index >= 0 && index < handles.Count ? handles[index] : null;
    }

    // The most matches passed to the page as the arguments of one call. Chromium pushes every
    // argument onto a stack of under 1 MB, so a call with more than about 118,000 of them fails
    // with "Maximum call stack size exceeded". This stays well clear of that, and a match set that
    // fits is sent in one call as before. Settable so tests can reach the batched path with a few
    // elements.
    internal static int MaxArgumentsPerCall { get; set; } = 50_000;

    // Runs _steps from firstStep onward in the page, starting from the given matches, which are
    // passed as the call's arguments. When a Has or HasNot base is resolved over the frame, its
    // matches follow them, and a first argument gives the length of each list.
    //
    // A match set too large for one call is first gathered into an array in the page, a batch per
    // call, and the steps then run with that array as their receiver and the last batch as their
    // arguments. The steps empty the array once they have read it, so the remote object left
    // behind holds no elements. Only Runtime.callFunctionOn is used to do it, so it works through
    // the WebDriver BiDi translation as the single call does.
    private async Task<Resolution> RunStepsInPageAsync(
        IReadOnlyList<IElementHandle> handles, int firstStep, CancellationToken ct)
    {
        var program = _stepsProgram ??= BuildStepsProgram(firstStep);

        var all = handles;
        var lengths = new List<int>(1 + program.FrameBases.Length) { handles.Count };
        if (program.FrameBases.Length > 0)
        {
            var combined = new List<IElementHandle>(handles);
            foreach (var inner in program.FrameBases)
            {
                var matches = await ResolveFrameBaseAsync(inner, ct).ConfigureAwait(false);
                combined.AddRange(matches);
                lengths.Add(matches.Count);
            }
            all = combined;
        }

        var receiver = ((ElementHandle)handles[0]).ObjectId;
        var start = 0;

        if (all.Count > MaxArgumentsPerCall)
        {
            // The array is made empty and filled afterwards rather than returned full, because
            // WebDriver BiDi serializes everything a call returns.
            var gathered = await CallInPageAsync(
                "function() { return []; }", receiver, arguments: null, ct).ConfigureAwait(false);
            receiver = gathered.Result.ObjectId ?? throw new MotusException(
                $"Resolving {Description} failed in the page: no array came back to gather the matches into.");

            for (; all.Count - start > MaxArgumentsPerCall; start += MaxArgumentsPerCall)
            {
                await CallInPageAsync(
                    "function() { for (var i = 0; i < arguments.length; i++) this.push(arguments[i]); }",
                    receiver, ToArguments(all, start, MaxArgumentsPerCall), ct).ConfigureAwait(false);
            }
        }

        var arguments = ToArguments(all, start, all.Count - start);
        if (program.FrameBases.Length > 0)
        {
            using var lengthsJson = JsonDocument.Parse("[" + string.Join(",", lengths) + "]");
            arguments = [new RuntimeCallArgument(Value: lengthsJson.RootElement.Clone()), .. arguments];
        }

        var result = await CallInPageAsync(program.Function, receiver, arguments, ct).ConfigureAwait(false);

        if (result.Result.ObjectId is null)
            return new Resolution([], firstStep, handles.Count);

        var props = await Session.SendAsync(
            "Runtime.getProperties",
            new RuntimeGetPropertiesParams(result.Result.ObjectId, OwnProperties: true),
            CdpJsonContext.Default.RuntimeGetPropertiesParams,
            CdpJsonContext.Default.RuntimeGetPropertiesResult,
            ct).ConfigureAwait(false);

        var found = new List<IElementHandle>();
        int? emptiedAt = null, inputCount = null;
        foreach (var prop in props.Result)
        {
            if (!int.TryParse(prop.Name, out var position))
                continue;
            if (prop.Value?.ObjectId is not null)
                found.Add(new ElementHandle(Session, prop.Value.ObjectId));
            else if (prop.Value?.Value is { ValueKind: JsonValueKind.Number } number)
            {
                if (position == 0) emptiedAt = number.GetInt32();
                else if (position == 1) inputCount = number.GetInt32();
            }
        }

        if (found.Count > 0)
            return new Resolution(found, EmptiedAtStep: -1, InputCount: 0);

        return emptiedAt is int offset && inputCount is int count
            ? new Resolution([], firstStep + offset, count)
            : new Resolution([], firstStep, handles.Count);
    }

    private static RuntimeCallArgument[] ToArguments(IReadOnlyList<IElementHandle> handles, int start, int count)
    {
        var arguments = new RuntimeCallArgument[count];
        for (var i = 0; i < count; i++)
            arguments[i] = new RuntimeCallArgument(ObjectId: ((ElementHandle)handles[start + i]).ObjectId);
        return arguments;
    }

    // A script that throws while resolving fails the same way on every attempt, an invalid chained
    // selector or a match set too large to pass, so it is reported with the page's own message in
    // an exception the retry loops do not take for an element that has not appeared yet. Only the
    // first line is kept, since the stack under it points into the engine's own script.
    private async Task<RuntimeCallFunctionOnResult> CallInPageAsync(
        string function, string objectId, RuntimeCallArgument[]? arguments, CancellationToken ct)
    {
        var result = await Session.SendAsync(
            "Runtime.callFunctionOn",
            new RuntimeCallFunctionOnParams(
                FunctionDeclaration: function,
                ObjectId: objectId,
                Arguments: arguments,
                ReturnByValue: false,
                AwaitPromise: false),
            CdpJsonContext.Default.RuntimeCallFunctionOnParams,
            CdpJsonContext.Default.RuntimeCallFunctionOnResult,
            ct).ConfigureAwait(false);

        if (result.ExceptionDetails is not null)
        {
            var reason = result.ExceptionDetails.Describe();
            var lineEnd = reason.IndexOf('\n');
            throw new MotusException(
                $"Resolving {Description} failed in the page: {(lineEnd < 0 ? reason : reason[..lineEnd])}");
        }

        return result;
    }

    // The in-page half of resolution. It receives the matches as its arguments and applies each
    // step to the list the previous one left, keeping the first occurrence of an element and the
    // order it was found in: a query lists each match's descendants in document order, match by
    // match, with those inside shadow roots after the ones in the match's own tree when it
    // pierces. It returns the elements that remain, or, when a step leaves none, that step's
    // position and how many elements went into it, as two numbers in place of elements.
    //
    // A Has or HasNot locator is a program of its own, run under each element the filter tests:
    // its base is queried under the element when it is CSS, and otherwise taken from the matches
    // resolved over the frame that lie under the element, inside shadow roots too when it
    // pierces. Its steps then run in order, and the element passes when anything is left.
    private StepsProgram BuildStepsProgram(int firstStep)
    {
        var anyPierce = false;
        var frameBases = new List<Locator>();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            WriteSteps(writer, _steps, firstStep, frameBases, ref anyPierce);

        var program = System.Text.Encoding.UTF8.GetString(stream.ToArray());

        // The shadow-walking query is left out when no step asks for it, so a chain that never
        // pierces never walks a shadow root.
        var shadowHelper = anyPierce
            ? """
                function queryShadow(root, sel) {
                    var results = Array.from(root.querySelectorAll(sel));
                    var all = root.querySelectorAll('*');
                    for (var i = 0; i < all.length; i++) {
                        var sr = all[i].shadowRoot;
                        if (sr) results = results.concat(queryShadow(sr, sel));
                    }
                    return results;
                }
            """
            : "";
        var query = anyPierce
            ? "pierce ? queryShadow(root, sel) : root.querySelectorAll(sel)"
            : "root.querySelectorAll(sel)";

        var function = "function() {\n" + shadowHelper + "\n    var steps = " + program + ";\n" + $$"""
                function query(root, sel, pierce) {
                    return {{query}};
                }
                function apply(step, current) {
                    var next = [], seen = new Set(), i, j;
                    if (step[0] === 'query') {
                        for (i = 0; i < current.length; i++) {
                            var found = query(current[i], step[1], step[2]);
                            for (j = 0; j < found.length; j++) {
                                if (!seen.has(found[j])) { seen.add(found[j]); next.push(found[j]); }
                            }
                        }
                    } else if (step[0] === 'parent') {
                        for (i = 0; i < current.length; i++) {
                            var e = current[i];
                            for (j = 0; j < step[1] && e; j++) e = e.parentElement;
                            if (e && !seen.has(e)) { seen.add(e); next.push(e); }
                        }
                    } else if (step[0] === 'index') {
                        var at = step[1] === -1 ? current.length - 1 : step[1];
                        if (at >= 0 && at < current.length) next.push(current[at]);
                    } else {
                        for (i = 0; i < current.length; i++) {
                            var el = current[i];
                            if (step[1] !== null && (el.textContent || '').indexOf(step[1]) === -1) continue;
                            if (step[2] !== null && !has(step[2], el)) continue;
                            if (step[3] !== null && has(step[3], el)) continue;
                            next.push(el);
                        }
                    }
                    return next;
                }
                // The frame-wide matches of a base, listed under every node they lie inside, so an
                // element's starting set is one lookup and keeps the order the matches came in.
                var under = [];
                function startUnder(sub, el) {
                    var byAncestor = under[sub[1]];
                    if (!byAncestor) {
                        byAncestor = under[sub[1]] = new Map();
                        var set = sets[sub[1]];
                        for (var i = 0; i < set.length; i++) {
                            var n = set[i];
                            while ((n = n.parentNode || (sub[2] && n.nodeType === 11 ? n.host : null))) {
                                var list = byAncestor.get(n);
                                if (!list) byAncestor.set(n, list = []);
                                list.push(set[i]);
                            }
                        }
                    }
                    return byAncestor.get(el) || [];
                }
                function has(sub, el) {
                    var current = sub[0] === 'query'
                        ? Array.prototype.slice.call(query(el, sub[1], sub[2]))
                        : startUnder(sub, el);
                    for (var s = 0; s < sub[3].length && current.length > 0; s++) current = apply(sub[3][s], current);
                    return current.length > 0;
                }
                var counted = {{(frameBases.Count > 0 ? "true" : "false")}};
                var all = Array.prototype.slice.call(arguments, counted ? 1 : 0);
                if (Array.isArray(this)) {
                    all = this.concat(all);
                    this.length = 0;
                }
                var lengths = counted ? arguments[0] : [all.length];
                var current = all.slice(0, lengths[0]), sets = [], from = lengths[0];
                for (var k = 1; k < lengths.length; k++) {
                    sets.push(all.slice(from, from + lengths[k]));
                    from += lengths[k];
                }
                for (var s = 0; s < steps.length; s++) {
                    var next = apply(steps[s], current);
                    if (next.length === 0) return [s, current.length];
                    current = next;
                }
                return current;
            }
            """;

        return new StepsProgram(function, [.. frameBases]);
    }

    // Writes the steps from the given position as the in-page program reads them, each one an
    // array that starts with its kind.
    private static void WriteSteps(
        Utf8JsonWriter writer, ChainStep[] steps, int firstStep, List<Locator> frameBases, ref bool anyPierce)
    {
        writer.WriteStartArray();
        for (var i = firstStep; i < steps.Length; i++)
        {
            writer.WriteStartArray();
            switch (steps[i])
            {
                case DescendantStep descendant:
                    writer.WriteStringValue("query");
                    writer.WriteStringValue(descendant.Selector);
                    writer.WriteBooleanValue(descendant.PierceShadow);
                    anyPierce |= descendant.PierceShadow;
                    break;
                case ParentStep parent:
                    writer.WriteStringValue("parent");
                    writer.WriteNumberValue(parent.Levels);
                    break;
                case IndexStep index:
                    writer.WriteStringValue("index");
                    writer.WriteNumberValue(index.Index);
                    break;
                case FilterStep filter:
                    writer.WriteStringValue("filter");
                    if (filter.HasText is null) writer.WriteNullValue();
                    else writer.WriteStringValue(filter.HasText);
                    WriteInner(writer, filter.Has, frameBases, ref anyPierce);
                    WriteInner(writer, filter.HasNot, frameBases, ref anyPierce);
                    break;
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
    }

    // Writes a Has or HasNot locator as where its matches start under an element, its
    // shadow-piercing setting and its steps. A base the page cannot query under an element is
    // added to frameBases, and its position there is where the in-page program finds its matches.
    private static void WriteInner(Utf8JsonWriter writer, Locator? inner, List<Locator> frameBases, ref bool anyPierce)
    {
        if (inner is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartArray();
        var (prefix, expression) = ParsePrefix(inner._selector);
        if (prefix == "css")
        {
            writer.WriteStringValue("query");
            writer.WriteStringValue(expression);
            anyPierce |= inner._basePierceShadow;
        }
        else
        {
            writer.WriteStringValue("frame");
            writer.WriteNumberValue(frameBases.Count);
            frameBases.Add(inner);
        }
        writer.WriteBooleanValue(inner._basePierceShadow);
        WriteSteps(writer, inner._steps, 0, frameBases, ref anyPierce);
        writer.WriteEndArray();
    }

    // Says where a chain came up empty. A locator with no query, parent, Has or HasNot step
    // reports its selector the way it always has. Otherwise the message names the part of the chain
    // that last matched something and the step that matched nothing after it, which keeps "the
    // parent matched nothing" apart from "the parent matched but nothing under it did", the failure
    // a portal causes. The exception carries the base selector as its Selector in every case.
    private ElementNotFoundException BuildNotFound(Resolution resolution)
    {
        if (!_steps.Any(s => s is DescendantStep or ParentStep or FilterStep { Has: not null } or FilterStep { HasNot: not null }))
            return new ElementNotFoundException(_selector, ContextUrl);

        var at = resolution.EmptiedAtStep;

        if (at >= 0 && _steps[at] is DescendantStep emptyQuery)
        {
            var message = $"Parent '{DescribePrefix(at)}' matched {resolution.InputCount} element(s), but descendant " +
                          $"selector '{emptyQuery.Selector}' returned no matches under any of them. " +
                          "If the descendant is rendered outside the parent's DOM subtree " +
                          "(for example, in a portal), query from the page root instead.";
            return new ElementNotFoundException(_selector, ContextUrl, message, innerException: null);
        }

        var nextQuery = Array.FindIndex(_steps, at + 1, s => s is DescendantStep);
        if (nextQuery >= 0)
        {
            var message = $"No element matches parent selector '{DescribePrefix(at + 1)}'. " +
                          $"No descendant query was attempted for '{((DescendantStep)_steps[nextQuery]).Selector}'.";
            return new ElementNotFoundException(_selector, ContextUrl, message, innerException: null);
        }

        if (at < 0)
            return new ElementNotFoundException(_selector, ContextUrl);

        var leftNone = $"No element found for {Description}: '{DescribePrefix(at)}' matched " +
                       $"{resolution.InputCount} element(s), and {_steps[at].Describe()} left none.";
        return new ElementNotFoundException(_selector, ContextUrl, leftNone, innerException: null);
    }

    private async Task<T> EvalOnElementAsync<T>(string objectId, string jsFunction,
        RuntimeCallArgument[]? args, CancellationToken ct)
    {
        var result = await Session.SendAsync(
            "Runtime.callFunctionOn",
            new RuntimeCallFunctionOnParams(
                FunctionDeclaration: jsFunction,
                ObjectId: objectId,
                Arguments: args,
                ReturnByValue: true,
                AwaitPromise: true),
            CdpJsonContext.Default.RuntimeCallFunctionOnParams,
            CdpJsonContext.Default.RuntimeCallFunctionOnResult,
            ct).ConfigureAwait(false);

        if (result.ExceptionDetails is not null)
            throw new InvalidOperationException(
                $"Evaluation failed: {result.ExceptionDetails.Describe()}");

        if (result.Result.Value is JsonElement element)
            return element.Deserialize<T>(CdpJsonContext.Default.Options)!;

        if (result.Result.Type == "undefined" ||
            (result.Result.Type == "object" && result.Result.Subtype == "null"))
            return default!;

        throw new InvalidOperationException(
            $"Cannot deserialize result of type '{result.Result.Type}'.");
    }

    private async Task EvalOnElementVoidAsync(string objectId, string jsFunction,
        RuntimeCallArgument[]? args, CancellationToken ct)
    {
        var result = await Session.SendAsync(
            "Runtime.callFunctionOn",
            new RuntimeCallFunctionOnParams(
                FunctionDeclaration: jsFunction,
                ObjectId: objectId,
                Arguments: args,
                ReturnByValue: false,
                AwaitPromise: true),
            CdpJsonContext.Default.RuntimeCallFunctionOnParams,
            CdpJsonContext.Default.RuntimeCallFunctionOnResult,
            ct).ConfigureAwait(false);

        if (result.ExceptionDetails is not null)
            throw new InvalidOperationException(
                $"Evaluation failed: {result.ExceptionDetails.Describe()}");
    }

    private async Task<BoundingBox> GetBoundingBoxOrThrowAsync(string objectId, CancellationToken ct)
    {
        // An element inside a frame measures itself against that frame's own viewport, but mouse
        // and touch input is dispatched in the page's coordinate space. Reading the rect through
        // the element would aim input at the frame's offset rather than the element, so a
        // frame-rooted locator measures with the box model, which is reported against the page.
        if (IsRootedInChildFrame)
        {
            var pageBox = await GetPageRelativeBoxAsync(objectId, ct).ConfigureAwait(false);
            if (pageBox is not null)
                return pageBox;
        }

        var box = await EvalOnElementAsync<BoundingBox?>(objectId,
            """
            function() {
                var r = this.getBoundingClientRect();
                if (r.width === 0 && r.height === 0) return null;
                return { x: r.x, y: r.y, width: r.width, height: r.height };
            }
            """, null, ct).ConfigureAwait(false);

        return box ?? throw new InvalidOperationException("Element has zero size bounding box.");
    }

    // Derives a page-relative box from the element's border quad, which DOM.getBoxModel reports
    // as [x1,y1, x2,y2, x3,y3, x4,y4] clockwise from the top left. Returns null when the box model
    // is unavailable, leaving the caller to fall back to measuring through the element.
    private async Task<BoundingBox?> GetPageRelativeBoxAsync(string objectId, CancellationToken ct)
    {
        var model = await _page.GetBoxModelAsync(objectId, ct, Session).ConfigureAwait(false);
        if (model is null || model.Model.Border.Length < 8)
            return null;

        var quad = model.Model.Border;
        var width = quad[2] - quad[0];
        var height = quad[5] - quad[1];

        if (width == 0 && height == 0)
            return null;

        // A frame in its own process measures against its own renderer, which knows nothing about
        // where it sits on the page, so its origin has to be added back on. A frame the page hosts
        // is already measured against the page and the offset is zero.
        var (offsetX, offsetY) = await _page.GetFrameOriginAsync(_frameRoot, ct).ConfigureAwait(false);

        return new BoundingBox(quad[0] + offsetX, quad[1] + offsetY, width, height);
    }

    // --- Action Hook Helper ---

    private async Task RunWithHooksAsync(string actionName, Func<Task> action)
    {
        ActionContext.CurrentSelector.Value = _selector;
        try
        {
            await _page.ContextInternal.LifecycleHooks.FireBeforeActionAsync(_page, actionName).ConfigureAwait(false);
            Exception? error = null;
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (MotusException mex) when (mex.Screenshot is null)
            {
                error = mex;
                await FailureCapture.AttachScreenshotAsync(mex, _page).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                error = ex;
                throw;
            }
            finally
            {
                await _page.ContextInternal.LifecycleHooks.FireAfterActionAsync(
                    _page, actionName, new ActionResult(actionName, error)).ConfigureAwait(false);
            }
        }
        finally
        {
            ActionContext.CurrentSelector.Value = null;
        }
    }

    private async Task<T> RunWithHooksAsync<T>(string actionName, Func<Task<T>> action)
    {
        ActionContext.CurrentSelector.Value = _selector;
        try
        {
            await _page.ContextInternal.LifecycleHooks.FireBeforeActionAsync(_page, actionName).ConfigureAwait(false);
            Exception? error = null;
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (MotusException mex) when (mex.Screenshot is null)
            {
                error = mex;
                await FailureCapture.AttachScreenshotAsync(mex, _page).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                error = ex;
                throw;
            }
            finally
            {
                await _page.ContextInternal.LifecycleHooks.FireAfterActionAsync(
                    _page, actionName, new ActionResult(actionName, error)).ConfigureAwait(false);
            }
        }
        finally
        {
            ActionContext.CurrentSelector.Value = null;
        }
    }

    // --- Chaining Properties ---

    public ILocator First => Append(new IndexStep(0));

    public ILocator Last => Append(new IndexStep(-1));

    public ILocator Nth(int index) => Append(new IndexStep(index));

    public ILocator Filter(LocatorOptions? options = null)
    {
        var filter = FilterStep.From(options);
        ChainStep[] steps = filter is null ? _steps : [.. _steps, filter];
        if (filter is not null)
            ThrowIfFilterLooksElsewhere([filter], resolving: false);
        var timeout = options?.Timeout ?? _defaultTimeout;

        if (options?.PierceShadow is not bool pierce)
            return new Locator(this, steps, timeout, _pierceShadow, _basePierceShadow);

        // A filter runs no query of its own, so its shadow-piercing setting is about the locator it
        // narrows: it applies to every query in the chain so far and to those chained after it.
        steps = [.. steps.Select(s => s is DescendantStep query ? query with { PierceShadow = pierce } : s)];
        return new Locator(this, steps, timeout, pierce, pierce);
    }

    ILocator ILocator.Locator(string selector, LocatorOptions? options = null)
    {
        var (parentSteps, remaining) = ParseParentPrefix(selector);

        // The options belong to this call: its shadow-piercing setting is the query's own, and its
        // filters narrow what this call matches, not what the chain before it matched.
        var added = new List<ChainStep>(3);
        if (parentSteps > 0)
            added.Add(new ParentStep(parentSteps));
        if (!string.IsNullOrEmpty(remaining))
        {
            // The page runs a chained selector with querySelectorAll, so it is CSS, with or
            // without the css= prefix.
            var (prefix, expression) = ParsePrefix(remaining);
            var pierce = options?.PierceShadow ?? _pierceShadow;
            added.Add(prefix == "css"
                ? new DescendantStep(expression, pierce)
                : new DescendantStep(remaining, pierce, Strategy: prefix));
        }
        if (FilterStep.From(options) is { } filter)
        {
            ThrowIfFilterLooksElsewhere([filter], resolving: false);
            added.Add(filter);
        }

        return Append(added, options);
    }

    // Parses a leading chain of ".." segments ("..", "../..", "../../..") with an optional remaining
    // CSS selector after the final slash. Returns (0, original) when the selector is not of this shape.
    internal static (int parentSteps, string remaining) ParseParentPrefix(string selector)
    {
        var trimmed = selector.AsSpan().Trim();
        if (trimmed.Length < 2) return (0, selector);

        int i = 0;
        int steps = 0;
        while (i + 1 < trimmed.Length && trimmed[i] == '.' && trimmed[i + 1] == '.')
        {
            // Must be followed by end, or '/', otherwise the leading ".." is coincidental (e.g. "..foo").
            if (i + 2 == trimmed.Length)
            {
                steps++;
                i += 2;
                break;
            }
            if (trimmed[i + 2] != '/') break;
            steps++;
            i += 3; // consume "../"
        }

        if (steps == 0) return (0, selector);

        return (steps, i >= trimmed.Length ? string.Empty : trimmed[i..].ToString());
    }

    // --- Action Methods ---

    // Everything that presses, taps, or points at the center of the element's box. The element is
    // scrolled into view before the stability and hit tests, since a point outside the viewport
    // hits nothing and the hit test could never pass for it.
    private const ActionabilityFlags PointerActionFlags =
        ActionabilityFlags.Visible | ActionabilityFlags.Enabled | ActionabilityFlags.ScrollIntoView |
        ActionabilityFlags.Stable | ActionabilityFlags.ReceivesEvents;

    // Scrolls the element into view for a pointer action, and for ScrollIntoViewIfNeededAsync.
    // Answers whether the element's center is inside the page's viewport afterwards.
    //
    // The in-page check sees every frame whose host element it can reach, which stops at the first
    // frame from another origin. Past that point only the page can say where the frame sits, so a
    // frame-rooted locator also measures the element in the page's coordinate space, the space
    // input is dispatched in. A scroll started inside such a frame reaches the page through
    // another process and lands a little later, so "not yet" sends the caller round again rather
    // than aiming at a position that is about to move.
    private async Task<bool> ScrollIntoViewAsync(string objectId, CancellationToken ct)
    {
        var scrolled = await ActionabilityChecker.ScrollIntoViewIfNeededAsync(Session, objectId, ct).ConfigureAwait(false);
        if (!IsRootedInChildFrame)
            return true;

        var box = await GetPageRelativeBoxAsync(objectId, ct).ConfigureAwait(false);
        var viewport = await GetPageViewportAsync(ct).ConfigureAwait(false);
        if (box is null || viewport is null)
            return true;

        var centerX = box.X + box.Width / 2;
        var centerY = box.Y + box.Height / 2;
        if (centerX >= 0 && centerX <= viewport.Value.Width && centerY >= 0 && centerY <= viewport.Value.Height)
            return true;

        if (!scrolled)
        {
            await EvalOnElementVoidAsync(objectId,
                "function() { this.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' }); }",
                null, ct).ConfigureAwait(false);
        }

        return false;
    }

    // The size of the page's own viewport, read from the top-level document. Null when it cannot be
    // read, which leaves the decision to the hit test.
    private async Task<(double Width, double Height)?> GetPageViewportAsync(CancellationToken ct)
    {
        var result = await _page.Session.SendAsync(
            "Runtime.evaluate",
            new RuntimeEvaluateParams(Expression: "[window.innerWidth, window.innerHeight]", ReturnByValue: true),
            CdpJsonContext.Default.RuntimeEvaluateParams,
            CdpJsonContext.Default.RuntimeEvaluateResult,
            ct).ConfigureAwait(false);

        if (result.ExceptionDetails is null
            && result.Result.Value is JsonElement { ValueKind: JsonValueKind.Array } size
            && size.GetArrayLength() == 2
            && size[0].ValueKind == JsonValueKind.Number
            && size[1].ValueKind == JsonValueKind.Number)
            return (size[0].GetDouble(), size[1].GetDouble());

        return null;
    }

    public Task ClickAsync(double? timeout = null) => ClickCoreAsync(options: null, timeout);

    public Task ClickAsync(MouseButtonOptions options, double? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ClickCoreAsync(options, timeout);
    }

    // One path for both clicks: the button and the modifiers only change what the mouse is told to
    // send, so the actionability checks and the center-of-the-box aim stay the same for a
    // right-click or a modified click as for a plain one.
    private async Task ClickCoreAsync(MouseButtonOptions? options, double? timeout)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync("click", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                PointerActionFlags,
                _selector, ActionTimeout(timeout), cts.Token, ScrollIntoViewAsync, Description).ConfigureAwait(false);
            var box = await GetBoundingBoxOrThrowAsync(objectId, cts.Token).ConfigureAwait(false);
            await _page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2, options).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task DblClickAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync("dblclick", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                PointerActionFlags,
                _selector, ActionTimeout(timeout), cts.Token, ScrollIntoViewAsync, Description).ConfigureAwait(false);
            var box = await GetBoundingBoxOrThrowAsync(objectId, cts.Token).ConfigureAwait(false);
            await _page.Mouse.DblClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task FillAsync(string value, double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync("fill", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.Enabled | ActionabilityFlags.Editable,
                _selector, ActionTimeout(timeout), cts.Token, description: Description).ConfigureAwait(false);
            await EvalOnElementVoidAsync(objectId,
                """
                function(value) {
                    this.focus();
                    this.value = value;
                    this.dispatchEvent(new Event('input', { bubbles: true }));
                    this.dispatchEvent(new Event('change', { bubbles: true }));
                }
                """,
                [new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(value))],
                cts.Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task ClearAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync("clear", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.Enabled | ActionabilityFlags.Editable,
                _selector, ActionTimeout(timeout), cts.Token, description: Description).ConfigureAwait(false);
            await EvalOnElementVoidAsync(objectId,
                """
                function() {
                    this.focus();
                    this.value = '';
                    this.dispatchEvent(new Event('input', { bubbles: true }));
                    this.dispatchEvent(new Event('change', { bubbles: true }));
                }
                """, null, cts.Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task TypeAsync(string text, KeyboardTypeOptions? options = null)
    {
        using var cts = BuildActionCts(options?.Timeout);
        await RunWithHooksAsync("type", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.Enabled | ActionabilityFlags.Editable,
                _selector, ActionTimeout(options?.Timeout), cts.Token, description: Description).ConfigureAwait(false);
            await EvalOnElementVoidAsync(objectId, "function() { this.focus(); }", null, cts.Token).ConfigureAwait(false);
            await _page.Keyboard.TypeAsync(text, options).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task PressAsync(string key, KeyboardPressOptions? options = null)
    {
        using var cts = BuildActionCts(options?.Timeout);
        await RunWithHooksAsync("press", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.Enabled,
                _selector, ActionTimeout(options?.Timeout), cts.Token, description: Description).ConfigureAwait(false);
            await EvalOnElementVoidAsync(objectId, "function() { this.focus(); }", null, cts.Token).ConfigureAwait(false);
            await _page.Keyboard.PressAsync(key, options).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public Task CheckAsync(double? timeout = null) => SetCheckedCoreAsync(true, "check", timeout);

    public Task UncheckAsync(double? timeout = null) => SetCheckedCoreAsync(false, "uncheck", timeout);

    public Task SetCheckedAsync(bool @checked, double? timeout = null) =>
        SetCheckedCoreAsync(@checked, @checked ? "check" : "uncheck", timeout);

    // Reads the checked state of a checkbox, a radio button, or an element with a checkable ARIA
    // role, as "kind:state" where kind is "radio" or "checkbox" and state is "true" or "false". A
    // label answers for the control it labels, which is also what a click on it toggles. Anything
    // else answers null, because it has no checked state for a click to change.
    private const string ReadCheckedStateJs = """
        function() {
            var el = this;
            if (el.tagName === 'LABEL' && el.control) el = el.control;
            if (el.tagName === 'INPUT' && (el.type === 'checkbox' || el.type === 'radio'))
                return (el.type === 'radio' ? 'radio:' : 'checkbox:') + (el.checked ? 'true' : 'false');
            var role = el.getAttribute('role');
            if (role === 'checkbox' || role === 'switch' || role === 'menuitemcheckbox')
                return 'checkbox:' + (el.getAttribute('aria-checked') === 'true' ? 'true' : 'false');
            if (role === 'radio' || role === 'menuitemradio')
                return 'radio:' + (el.getAttribute('aria-checked') === 'true' ? 'true' : 'false');
            return null;
        }
        """;

    private async Task<(bool IsRadio, bool IsChecked)> ReadCheckedStateAsync(string objectId, CancellationToken ct)
    {
        var state = await EvalOnElementAsync<string?>(objectId, ReadCheckedStateJs, null, ct).ConfigureAwait(false)
            ?? throw new MotusException(
                $"Cannot check or uncheck '{_selector}': it is not a checkbox, a radio button, or an element with a checkable role.");

        return (state.StartsWith("radio:", StringComparison.Ordinal), state.EndsWith(":true", StringComparison.Ordinal));
    }

    // Clicks the element only when its state differs from the one asked for, then reads the state
    // back. A click can land and still change nothing: a handler that cancels it, a page that
    // re-renders the box unchecked, a click that reached some other element. Returning normally in
    // any of those cases would report a state the page does not have.
    private async Task SetCheckedCoreAsync(bool target, string actionName, double? timeout)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync(actionName, async () =>
        {
            // The state is read before the pointer checks, so a box that is already as asked is
            // left alone: not scrolled to, and not waited on while something else covers it.
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.Enabled,
                _selector, ActionTimeout(timeout), cts.Token, description: Description).ConfigureAwait(false);

            var (isRadio, isChecked) = await ReadCheckedStateAsync(objectId, cts.Token).ConfigureAwait(false);
            if (isChecked == target)
                return;

            if (isRadio && !target)
                throw new MotusException(
                    $"Cannot uncheck '{_selector}': it is a radio button, which is only unchecked by checking another in its group.");

            objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                PointerActionFlags,
                _selector, ActionTimeout(timeout), cts.Token, ScrollIntoViewAsync, Description).ConfigureAwait(false);

            var box = await GetBoundingBoxOrThrowAsync(objectId, cts.Token).ConfigureAwait(false);
            await _page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2).ConfigureAwait(false);

            bool nowChecked;
            try
            {
                (_, nowChecked) = await ReadCheckedStateAsync(objectId, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or MotusProtocolException)
            {
                // The click took the document with it, as a box that submits its form does. There is
                // nothing left to read, and the page moving on is the click having landed.
                return;
            }

            if (nowChecked != target)
                throw new MotusException(
                    $"Clicking '{_selector}' did not {actionName} it: it is still {(nowChecked ? "checked" : "unchecked")}. " +
                    "A handler may have cancelled the click, or the page may have reset the state.");
        }).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<string>> SelectOptionAsync(params string[] values)
        => SelectOptionAsync(values, timeout: null);

    public async Task<IReadOnlyList<string>> SelectOptionAsync(string[] values, double? timeout)
    {
        using var cts = BuildActionCts(timeout);
        return await RunWithHooksAsync("selectOption", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.Enabled,
                _selector, ActionTimeout(timeout), cts.Token, description: Description).ConfigureAwait(false);
            return await EvalOnElementAsync<string[]>(objectId,
                """
                function(values) {
                    const options = Array.from(this.options);
                    const selected = [];
                    for (const opt of options) {
                        opt.selected = values.includes(opt.value);
                        if (opt.selected) selected.push(opt.value);
                    }
                    this.dispatchEvent(new Event('input', { bubbles: true }));
                    this.dispatchEvent(new Event('change', { bubbles: true }));
                    return selected;
                }
                """,
                [new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(values))],
                cts.Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task SetInputFilesAsync(IEnumerable<FilePayload> files, double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync("setInputFiles", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.Enabled,
                _selector, ActionTimeout(timeout), cts.Token, description: Description).ConfigureAwait(false);
            // The browser stores the paths and reads the bytes lazily, possibly long
            // after this call returns (e.g. a change handler awaiting file.arrayBuffer(),
            // or a framework streaming the file to a server). The backing files must
            // therefore outlive this action: each call gets a unique directory that the
            // owning page deletes when it is disposed.
            var uploadDir = Path.Combine(Path.GetTempPath(), "motus-upload", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(uploadDir);
            _page.RegisterUploadTempDir(uploadDir);

            var tempFiles = new List<string>();
            foreach (var file in files)
            {
                var tempPath = Path.Combine(uploadDir, file.Name);
                await File.WriteAllBytesAsync(tempPath, file.Buffer).ConfigureAwait(false);
                tempFiles.Add(tempPath);
            }

            await Session.SendAsync(
                "DOM.setFileInputFiles",
                new DomSetFileInputFilesParams(
                    Files: tempFiles.ToArray(),
                    ObjectId: objectId),
                CdpJsonContext.Default.DomSetFileInputFilesParams,
                CdpJsonContext.Default.DomSetFileInputFilesResult,
                cts.Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task HoverAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync("hover", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                ActionabilityFlags.Visible | ActionabilityFlags.ScrollIntoView | ActionabilityFlags.Stable | ActionabilityFlags.ReceivesEvents,
                _selector, ActionTimeout(timeout), cts.Token, ScrollIntoViewAsync, Description).ConfigureAwait(false);
            var box = await GetBoundingBoxOrThrowAsync(objectId, cts.Token).ConfigureAwait(false);
            await _page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task FocusAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
            _page, Session, ResolveObjectIdCoreAsync,
            ActionabilityFlags.None,
            _selector, ActionTimeout(timeout), cts.Token, description: Description).ConfigureAwait(false);
        await EvalOnElementVoidAsync(objectId, "function() { this.focus(); }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task TapAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        await RunWithHooksAsync("tap", async () =>
        {
            var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
                _page, Session, ResolveObjectIdCoreAsync,
                PointerActionFlags,
                _selector, ActionTimeout(timeout), cts.Token, ScrollIntoViewAsync, Description).ConfigureAwait(false);
            var box = await GetBoundingBoxOrThrowAsync(objectId, cts.Token).ConfigureAwait(false);
            await _page.Touchscreen.TapAsync(box.X + box.Width / 2, box.Y + box.Height / 2).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task ScrollIntoViewIfNeededAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
            _page, Session, ResolveObjectIdCoreAsync,
            ActionabilityFlags.None,
            _selector, ActionTimeout(timeout), cts.Token, description: Description).ConfigureAwait(false);
        await ScrollIntoViewAsync(objectId, cts.Token).ConfigureAwait(false);
    }

    public async Task<byte[]> ScreenshotAsync(ScreenshotOptions? options = null)
    {
        using var cts = BuildActionCts(null);
        var objectId = await ActionabilityChecker.WaitForActionabilityAsync(
            _page, Session, ResolveObjectIdCoreAsync,
            ActionabilityFlags.Visible,
            _selector, ActionTimeout(null), cts.Token, description: Description).ConfigureAwait(false);
        var box = await GetBoundingBoxOrThrowAsync(objectId, cts.Token).ConfigureAwait(false);

        var format = options?.Type == ScreenshotType.Jpeg ? "jpeg" : "png";
        var quality = options?.Type == ScreenshotType.Jpeg ? options.Quality : null;

        // Capture is the page's to do, not the frame's. A renderer hosting a frame refuses the
        // command outright, and the clip is already in the page's coordinate space, which is the
        // space the page session expects. Every other command here follows the element's session
        // because it carries a remote object id; this one carries only a rectangle.
        var result = await _page.Session.SendAsync(
            "Page.captureScreenshot",
            new PageCaptureScreenshotWithClipParams(
                Clip: new PageClipRect(box.X, box.Y, box.Width, box.Height),
                Format: format,
                Quality: quality),
            CdpJsonContext.Default.PageCaptureScreenshotWithClipParams,
            CdpJsonContext.Default.PageCaptureScreenshotResult,
            cts.Token).ConfigureAwait(false);

        var bytes = Convert.FromBase64String(result.Data);

        if (options?.Path is not null)
        {
            var dir = Path.GetDirectoryName(options.Path);
            if (dir is not null)
                Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(options.Path, bytes).ConfigureAwait(false);
        }

        return bytes;
    }

    public async Task DispatchEventAsync(string type, object? eventInit = null)
    {
        using var cts = BuildActionCts(null);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        await EvalOnElementVoidAsync(objectId,
            """
            function(type, eventInit) {
                const event = new Event(type, eventInit || { bubbles: true });
                this.dispatchEvent(event);
            }
            """,
            [
                new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(type)),
                new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(eventInit))
            ], cts.Token).ConfigureAwait(false);
    }

    public async Task<T> EvaluateAsync<T>(string expression, object? arg = null)
    {
        using var cts = BuildActionCts(null);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        var args = arg is not null
            ? new[] { new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(arg)) }
            : (RuntimeCallArgument[]?)null;
        return await EvalOnElementAsync<T>(objectId, expression, args, cts.Token).ConfigureAwait(false);
    }

    public async Task<T> EvaluateWithElementAsync<T>(string pageFunction, object? arg = null)
    {
        using var cts = BuildActionCts(null);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        var elementArg = new RuntimeCallArgument(ObjectId: objectId);
        var args = arg is not null
            ? new[] { elementArg, new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(arg)) }
            : new[] { elementArg };
        return await EvalOnElementAsync<T>(objectId, pageFunction, args, cts.Token).ConfigureAwait(false);
    }

    // --- Query Methods ---

    public async Task<string?> TextContentAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<string?>(objectId, "function() { return this.textContent; }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task<string> InnerTextAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<string>(objectId, "function() { return this.innerText; }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task<string> InnerHTMLAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<string>(objectId, "function() { return this.innerHTML; }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task<string?> GetAttributeAsync(string name, double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<string?>(objectId,
            "function(name) { return this.getAttribute(name); }",
            [new RuntimeCallArgument(Value: JsonSerializer.SerializeToElement(name))], cts.Token).ConfigureAwait(false);
    }

    public async Task<string> InputValueAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<string>(objectId, "function() { return this.value; }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task<BoundingBox?> BoundingBoxAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);

        // Reported in the page's coordinate space, the same space input is dispatched in, so a box
        // read here can be handed straight to the mouse. Measuring through the element instead
        // would answer in the frame's own space and quietly disagree with where a click lands.
        if (IsRootedInChildFrame)
        {
            var pageBox = await GetPageRelativeBoxAsync(objectId, cts.Token).ConfigureAwait(false);
            if (pageBox is not null)
                return pageBox;
        }

        return await EvalOnElementAsync<BoundingBox?>(objectId,
            """
            function() {
                var r = this.getBoundingClientRect();
                if (r.width === 0 && r.height === 0) return null;
                return { x: r.x, y: r.y, width: r.width, height: r.height };
            }
            """, null, cts.Token).ConfigureAwait(false);
    }

    public async Task<int> CountAsync()
    {
        using var cts = BuildActionCts(null);
        var handles = await ResolveAllHandlesAsync(cts.Token).ConfigureAwait(false);
        return handles.Count;
    }

    public async Task<IReadOnlyList<string>> AllInnerTextsAsync()
    {
        using var cts = BuildActionCts(null);
        var handles = await ResolveAllHandlesAsync(cts.Token).ConfigureAwait(false);
        var results = new List<string>();
        foreach (var handle in handles)
        {
            var objectId = ((ElementHandle)handle).ObjectId;
            var text = await EvalOnElementAsync<string>(objectId,
                "function() { return this.innerText; }", null, cts.Token).ConfigureAwait(false);
            results.Add(text);
        }
        return results;
    }

    public async Task<IReadOnlyList<string>> AllTextContentsAsync()
    {
        using var cts = BuildActionCts(null);
        var handles = await ResolveAllHandlesAsync(cts.Token).ConfigureAwait(false);
        var results = new List<string>();
        foreach (var handle in handles)
        {
            var text = await handle.TextContentAsync(cts.Token).ConfigureAwait(false);
            results.Add(text ?? string.Empty);
        }
        return results;
    }

    // --- State Query Methods ---

    public async Task<bool> IsCheckedAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId, "function() { return !!this.checked; }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task<bool> IsDisabledAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId, "function() { return !!this.disabled; }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task<bool> IsEnabledAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId, "function() { return !this.disabled; }", null, cts.Token).ConfigureAwait(false);
    }

    public async Task<bool> IsEditableAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId,
            """
            function() {
                if (this.contentEditable === 'true') return true;
                var tag = this.tagName.toLowerCase();
                if (tag === 'input' || tag === 'textarea' || tag === 'select') return !this.disabled && !this.readOnly;
                return false;
            }
            """, null, cts.Token).ConfigureAwait(false);
    }

    // A locator that matches nothing answers "not visible" rather than throwing, as Playwright's
    // does: visibility is a question about what the user can see, and an element that is not in
    // the document is not seen.
    public async Task<bool> IsVisibleAsync(double? timeout = null)
    {
        try
        {
            return await IsVisibleCoreAsync(timeout).ConfigureAwait(false);
        }
        catch (ElementNotFoundException)
        {
            return false;
        }
    }

    // The visibility check without the absence mapping, for callers that need to tell an absent
    // element from a hidden one, such as an assertion reporting what it last saw.
    internal async Task<bool> IsVisibleCoreAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId,
            """
            function() {
                var style = window.getComputedStyle(this);
                if (style.display === 'none') return false;
                if (style.visibility === 'hidden') return false;
                if (parseFloat(style.opacity) === 0) return false;
                var r = this.getBoundingClientRect();
                return r.width > 0 && r.height > 0;
            }
            """, null, cts.Token).ConfigureAwait(false);
    }

    public async Task<bool> IsHiddenAsync(double? timeout = null)
    {
        return !await IsVisibleAsync(timeout).ConfigureAwait(false);
    }

    // --- Waiting ---

    public async Task WaitForAsync(ElementState? state = null, double? timeout = null)
    {
        var target = state ?? ElementState.Visible;
        using var cts = BuildActionCts(timeout);
        var ct = cts.Token;

        // The timeout is caught around the whole loop. Nearly all of a wait is spent in the delay
        // between polls, so that is where the cancellation almost always lands.
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var satisfied = target switch
                    {
                        ElementState.Attached => await TryResolveExistsAsync(ct).ConfigureAwait(false),
                        ElementState.Detached => !await TryResolveExistsAsync(ct).ConfigureAwait(false),
                        ElementState.Visible => await TryCheckVisibleAsync(ct).ConfigureAwait(false),
                        ElementState.Hidden => await TryCheckHiddenAsync(ct).ConfigureAwait(false),
                        _ => false,
                    };
                    if (satisfied) return;
                }
                catch (Exception ex) when (ex is InvalidOperationException or MotusSelectorException
                    && target is ElementState.Detached or ElementState.Hidden)
                {
                    return; // element not found satisfies Detached/Hidden
                }
                catch (Exception ex) when (ex is InvalidOperationException or MotusSelectorException)
                { /* not found, retry for Attached/Visible */ }

                await Task.Delay(ActionabilityChecker.PollingIntervalMs, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw new WaitTimeoutException(
                condition: target.ToString(),
                timeoutDuration: TimeSpan.FromMilliseconds(timeout ?? _defaultTimeout ?? ActionabilityChecker.DefaultTimeoutMs),
                lastEvaluatedValue: null,
                message: _steps.Length == 0
                    ? $"WaitForAsync('{target}') timed out for selector '{_selector}'."
                    : $"WaitForAsync('{target}') timed out for {Description}.");
        }
    }

    private async Task<bool> TryResolveExistsAsync(CancellationToken ct)
    {
        await ResolveObjectIdCoreAsync(ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> TryCheckVisibleAsync(CancellationToken ct)
    {
        var objectId = await ResolveObjectIdCoreAsync(ct).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId,
            """
            function() {
                var style = window.getComputedStyle(this);
                if (style.display === 'none') return false;
                if (style.visibility === 'hidden') return false;
                if (parseFloat(style.opacity) === 0) return false;
                var r = this.getBoundingClientRect();
                return r.width > 0 && r.height > 0;
            }
            """, null, ct).ConfigureAwait(false);
    }

    private async Task<bool> TryCheckHiddenAsync(CancellationToken ct)
    {
        var objectId = await ResolveObjectIdCoreAsync(ct).ConfigureAwait(false);
        return await EvalOnElementAsync<bool>(objectId,
            """
            function() {
                var style = window.getComputedStyle(this);
                return style.display === 'none' || style.visibility === 'hidden' ||
                       parseFloat(style.opacity) === 0 ||
                       this.getBoundingClientRect().width === 0;
            }
            """, null, ct).ConfigureAwait(false);
    }

    // --- IWaitCondition Polling ---

    internal async Task WaitForConditionAsync(IWaitCondition condition, WaitConditionOptions? options = null)
    {
        var timeoutMs = options?.Timeout ?? (int)(_defaultTimeout ?? ActionabilityChecker.DefaultTimeoutMs);
        var intervalMs = options?.PollingInterval ?? ActionabilityChecker.PollingIntervalMs;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_page.PageLifetimeToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));

        try
        {
            while (true)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (await condition.EvaluateAsync(_page, options).ConfigureAwait(false))
                    return;
                await Task.Delay(intervalMs, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw new WaitTimeoutException(
                condition: condition.ConditionName,
                timeoutDuration: TimeSpan.FromMilliseconds(timeoutMs),
                lastEvaluatedValue: null,
                message: $"WaitForCondition('{condition.ConditionName}') timed out after {timeoutMs}ms.");
        }
    }

    // --- Element Handles ---

    public async Task<IElementHandle> ElementHandleAsync(double? timeout = null)
    {
        using var cts = BuildActionCts(timeout);
        var objectId = await ResolveObjectIdCoreAsync(cts.Token).ConfigureAwait(false);
        return new ElementHandle(Session, objectId);
    }

    public async Task<IReadOnlyList<IElementHandle>> ElementHandlesAsync()
    {
        using var cts = BuildActionCts(null);
        return await ResolveAllHandlesAsync(cts.Token).ConfigureAwait(false);
    }
}
