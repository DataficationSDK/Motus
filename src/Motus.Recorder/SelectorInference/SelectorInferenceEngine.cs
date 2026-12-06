using System.Text.Json;
using Motus.Abstractions;

namespace Motus.Recorder.SelectorInference;

/// <summary>
/// Determines the best unique selector for an element at a given coordinate using
/// registered selector strategies in priority order.
/// </summary>
internal sealed class SelectorInferenceEngine
{
    private readonly IReadOnlyList<ISelectorStrategy> _strategies;
    private readonly Page _page;
    private readonly SelectorInferenceOptions _options;

    internal SelectorInferenceEngine(
        IReadOnlyList<ISelectorStrategy> strategiesByPriority,
        Page page,
        SelectorInferenceOptions? options = null)
    {
        _strategies = strategiesByPriority;
        _page = page;
        _options = options ?? new SelectorInferenceOptions();
    }

    /// <summary>
    /// Infers a unique selector for the element at the given coordinates.
    /// When a <paramref name="targetId"/> is provided, retrieves the element captured
    /// at event time (surviving DOM mutations), along with the selectors the in-page strategies
    /// built for it then. Falls back to coordinate-based hit-testing.
    /// </summary>
    internal async Task<string?> InferAsync(double x, double y, int? targetId, CancellationToken ct)
    {
        var result = await InferDetailedAsync(x, y, targetId, ct).ConfigureAwait(false);
        return result.Selector;
    }

    /// <summary>
    /// Same as <see cref="InferAsync"/> but also returns the CDP backend node ID and
    /// the locator factory method name, for manifest/fingerprint emission.
    /// </summary>
    internal async Task<SelectorInferenceResult> InferDetailedAsync(
        double x, double y, int? targetId, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.InferenceTimeout);
        var linkedCt = timeoutCts.Token;

        try
        {
            ElementHandle? element = null;
            int? backendNodeId = null;
            IReadOnlyDictionary<string, string?>? atEvent = null;

            if (targetId is not null)
            {
                element = await ResolveTargetAsync(targetId.Value, linkedCt);
                if (element is not null)
                    atEvent = await ReadEventTimeSelectorsAsync(targetId.Value, linkedCt);
            }

            if (element is null)
            {
                var coord = await ResolveByCoordinatesAsync(x, y, linkedCt);
                element = coord.Handle;
                backendNodeId = coord.BackendNodeId;
            }

            if (backendNodeId is null)
            {
                backendNodeId = await TryGetBackendNodeIdAsync(element!, linkedCt);
            }

            foreach (var strategy in _strategies)
            {
                try
                {
                    var selector = await strategy.GenerateSelector(element!, linkedCt);

                    // The page's handlers have run since the event. When this strategy built
                    // another selector inside the event, they changed the element or the page
                    // around it, and the selector from the event describes the page a replay
                    // starts from.
                    if (atEvent is not null
                        && strategy is IInPageSelectorGenerator inPage
                        && atEvent.TryGetValue(strategy.StrategyName, out var generated))
                    {
                        var eventSelector = inPage.ToSelector(generated);
                        if (!string.Equals(eventSelector, selector, StringComparison.Ordinal))
                        {
                            if (await HoldsFromEventAsync(strategy, selector, eventSelector, backendNodeId, linkedCt))
                                return new SelectorInferenceResult(eventSelector, "Locator", backendNodeId);

                            // The element can read exactly as it did while the form differs,
                            // because the action added or removed an element the strategy looked
                            // at to choose the form, such as a status line that repeats a button's
                            // label. The selector from the event may then find that new element.
                            // The current one reads the target as the event did, so it gets the
                            // check that any selector whose reading never changed gets.
                            if (selector is null || eventSelector is null
                                || !inPage.ReadsAlike(eventSelector, selector))
                                continue;
                        }
                    }

                    if (selector is null || selector.Length > _options.MaxSelectorLength)
                        continue;

                    var matches = await strategy.ResolveAsync(
                        selector, _page.MainFrame, pierceShadow: true, linkedCt);

                    if (matches.Count == 1)
                        return new SelectorInferenceResult(selector, "Locator", backendNodeId);
                }
                catch
                {
                    // Strategy failed; try next
                }
            }

            return new SelectorInferenceResult(null, null, backendNodeId);
        }
        catch (OperationCanceledException)
        {
            return new SelectorInferenceResult(null, null, null);
        }
        catch
        {
            return new SelectorInferenceResult(null, null, null);
        }
    }

    private async Task<ElementHandle?> ResolveTargetAsync(int targetId, CancellationToken ct)
    {
        try
        {
            var result = await _page.Session.SendAsync(
                "Runtime.evaluate",
                new RuntimeEvaluateParams(
                    Expression: $"window.__motus_get_target__({targetId})",
                    ReturnByValue: false,
                    AwaitPromise: false),
                CdpJsonContext.Default.RuntimeEvaluateParams,
                CdpJsonContext.Default.RuntimeEvaluateResult,
                ct).ConfigureAwait(false);

            if (result.ExceptionDetails is not null || result.Result.ObjectId is null)
                return null;

            return new ElementHandle(_page.Session, result.Result.ObjectId);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Decides whether a selector built inside the event can stand for the element. The page it
    /// was built on is gone, so both checks run on the page as it is now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The strategy's selector for the element as it is now must find the element and nothing
    /// else, the check every recorded selector passes. That shows the strategy's reading of this
    /// element agrees with its own resolution, which a role name, read from the element by a
    /// heuristic while the accessibility tree has the final say, does not always do.
    /// </para>
    /// <para>
    /// The selector from the event must find no element other than this one. It may find nothing,
    /// since the element no longer reads as it did; any other element it finds is taken to have
    /// been there at the event too, and so to be found on replay as well.
    /// </para>
    /// </remarks>
    private async Task<bool> HoldsFromEventAsync(
        ISelectorStrategy strategy, string? current, string? fromEvent, int? targetNodeId, CancellationToken ct)
    {
        if (current is null || fromEvent is null || targetNodeId is null
            || fromEvent.Length > _options.MaxSelectorLength)
            return false;

        var currentMatches = await strategy.ResolveAsync(
            current, _page.MainFrame, pierceShadow: true, ct).ConfigureAwait(false);
        if (currentMatches.Count != 1 || !await IsNodeAsync(currentMatches[0], targetNodeId.Value, ct))
            return false;

        var eventMatches = await strategy.ResolveAsync(
            fromEvent, _page.MainFrame, pierceShadow: true, ct).ConfigureAwait(false);
        foreach (var match in eventMatches)
        {
            if (!await IsNodeAsync(match, targetNodeId.Value, ct))
                return false;
        }

        return true;
    }

    private async Task<bool> IsNodeAsync(IElementHandle handle, int backendNodeId, CancellationToken ct)
        => handle is ElementHandle element
           && await TryGetBackendNodeIdAsync(element, ct).ConfigureAwait(false) == backendNodeId;

    /// <summary>
    /// Reads the selectors the in-page strategies built for the target inside its event, keyed by
    /// strategy name, or null when the page kept none.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string?>?> ReadEventTimeSelectorsAsync(
        int targetId, CancellationToken ct)
    {
        try
        {
            var result = await _page.Session.SendAsync(
                "Runtime.evaluate",
                new RuntimeEvaluateParams(
                    Expression: $"window.__motus_get_target_selectors__({targetId})",
                    ReturnByValue: true,
                    AwaitPromise: false),
                CdpJsonContext.Default.RuntimeEvaluateParams,
                CdpJsonContext.Default.RuntimeEvaluateResult,
                ct).ConfigureAwait(false);

            if (result.ExceptionDetails is not null
                || result.Result.Value is not { ValueKind: JsonValueKind.Object } value)
                return null;

            var selectors = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                selectors[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()
                    : null;
            }

            return selectors;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<CoordinateResolution> ResolveByCoordinatesAsync(double x, double y, CancellationToken ct)
    {
        var nodeResult = await _page.Session.SendAsync(
            "DOM.getNodeForLocation",
            new DomGetNodeForLocationParams((int)x, (int)y),
            CdpJsonContext.Default.DomGetNodeForLocationParams,
            CdpJsonContext.Default.DomGetNodeForLocationResult,
            ct);

        var handle = await SelectorStrategyHelpers.ResolveNodeToHandleAsync(
            _page.GetFrameForSelectors(), nodeResult.BackendNodeId, ct);

        return new CoordinateResolution(handle, nodeResult.BackendNodeId);
    }

    private async Task<int?> TryGetBackendNodeIdAsync(ElementHandle element, CancellationToken ct)
    {
        try
        {
            var describe = await _page.Session.SendAsync(
                "DOM.describeNode",
                new DomDescribeNodeParams(ObjectId: element.ObjectId),
                CdpJsonContext.Default.DomDescribeNodeParams,
                CdpJsonContext.Default.DomDescribeNodeResult,
                ct).ConfigureAwait(false);

            return describe.Node.BackendNodeId;
        }
        catch
        {
            return null;
        }
    }

    private readonly record struct CoordinateResolution(ElementHandle Handle, int BackendNodeId);
}

internal sealed record SelectorInferenceResult(
    string? Selector,
    string? LocatorMethod,
    int? BackendNodeId);
