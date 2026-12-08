# Selectors and Assertions

Motus provides a layered system for locating elements and verifying page state. The selector system routes prefixed strings to pluggable resolution strategies, and the assertion engine wraps those resolutions in a polling retry loop that tolerates transient DOM and protocol errors. Both layers are extensible through the `Motus.Abstractions` plugin interfaces.

---

## Selector System

### SelectorStrategyRegistry

`SelectorStrategyRegistry` (internal, `Motus` namespace) is a thread-safe dictionary that maps strategy names to `ISelectorStrategy` implementations. All reads and writes are guarded by a `lock` on a private `object` field.

Key behaviors:

- `Register(ISelectorStrategy)` stores or overwrites by `strategy.StrategyName` (case-insensitive, `StringComparer.OrdinalIgnoreCase`).
- `TryGetStrategy(string prefix, out ISelectorStrategy?)` returns whether a named strategy exists.
- `GetDefault()` returns the `"css"` strategy unconditionally. This is the fallback used when no prefix is found in a selector string.
- `GetAllByPriority()` returns a snapshot of all registered strategies sorted by `Priority` descending. This ordering drives the recorder's selector inference.

### Built-in Strategies

These strategies are registered at startup. The prefix is the string that appears before `=` in a selector expression (for example, `role=button`).

| Strategy | Prefix | Priority | Resolution mechanism |
|---|---|---|---|
| Backend node ID | `_node` | 100 | CDP `DOM.resolveNode` for a node ID read from an accessibility snapshot |
| TestId | `data-testid` (configurable) | 40 | CSS attribute selector via recursive shadow DOM traversal |
| Role | `role` | 30 | CDP `Accessibility.queryAXTree` with optional name filter |
| Text | `text` | 20 | JavaScript matching of the innermost element holding the text, shared with `GetByText`; see below |
| CSS | `css` | 10 | `querySelectorAll` with optional recursive shadow DOM traversal |
| XPath | `xpath` | 10 | `document.evaluate` with `ORDERED_NODE_SNAPSHOT_TYPE`; no shadow piercing |
| GetBy text, label, attribute | `_text`, `_label`, `_attr` | 0 | JavaScript text, label and attribute matching behind the `GetBy*` factories; see below |

The prefixes that start with an underscore are reserved for selectors Motus builds itself. They resolve like any other prefix but never generate a selector for the recorder.

### Locator factories

The `GetBy*` methods on `IPage` and `IFrame` build a selector for one of the strategies above:

| Factory | Selector it builds | Matches |
|---|---|---|
| `GetByRole(role, name)` | `role=button[name="Save"]` | The accessibility tree: implicit roles and computed accessible names |
| `GetByText(text, exact)` | `_text="Save"i` | The innermost element whose text matches; `input` buttons by their value |
| `GetByLabel(text, exact)` | `_label="Email"i` | Elements labelled by `aria-labelledby`, `aria-label`, or an associated `<label>` |
| `GetByPlaceholder(text, exact)` | `_attr=placeholder="Search"i` | The `placeholder` attribute |
| `GetByTitle(text, exact)` | `_attr=title="Close"i` | The `title` attribute |
| `GetByAltText(text, exact)` | `_attr=alt="Logo"i` | The `alt` attribute |
| `GetByTestId(id)` | `[data-testid="submit"]` | The `data-testid` attribute, through the CSS strategy |

The text-based factories write their text as a JSON string literal followed by a flag. `i`, used when `exact` is omitted or false, matches a case-insensitive substring. `s`, used when `exact` is true, matches the whole string case-sensitively. Both collapse runs of whitespace and trim the ends before comparing, so indentation in the markup never decides a match. Quoting the text as JSON keeps any quote, bracket or backslash in it from ending the selector early.

`GetByLabel` reads an element's labels in the same order of precedence a browser computes a name from: the elements named by `aria-labelledby` when it resolves to any, otherwise a non-empty `aria-label`, otherwise the `<label>` elements associated with a form control through `for` or by wrapping it.

`GetByRole` matches the accessible name exactly, as `Accessibility.queryAXTree` does. Elements the accessibility tree ignores, such as one inside `display: none` or `aria-hidden="true"`, never match. It needs a Chromium-based browser; see [On Firefox](#on-firefox).

### Resolution scope: the page, or one frame

Every strategy resolves against a frame, and which frame that is comes from where the locator was built. A locator from `IPage` is rooted at the main frame; one from `IFrame` is rooted at that frame and resolves in that frame's document only. A selector that would match in two frames matches just the one the locator came from.

The frame root decides two things at once: the execution context the strategy queries in, and the protocol session the query is sent on. For a frame the browser renders in its own process, the session is the frame's own rather than the page's, and every element handle the strategy returns is bound to that session. Neither is visible to the caller, and code written for a same-process frame works unchanged when the browser isolates it.

One consequence is worth stating because it is easy to assume otherwise. A backend node identifier, and the `_node` selector built from it, is only meaningful on the session that reported it. A node read from one frame's accessibility tree has to be addressed through that same frame.

Measurement follows the same root. `ILocator.BoundingBoxAsync` reports page coordinates for a frame-rooted locator, so a box can be handed to `page.Mouse` directly, which is where input is dispatched.

See [Frames and iframes](../guides/frames-and-iframes.md) for the caller-facing view.

### Chained locators

A locator is its base selector followed by the steps chained onto it, kept in the order they were written: a descendant query from `Locator(css)`, a walk up from `Locator("..")`, an index from `First`, `Last` or `Nth`, and a filter from `HasText`, `Has` and `HasNot`, whether they were passed to `Locator` or to `Filter`. Each step applies to the matches the steps before it produced, so `Locator(".cell").Nth(1).Locator("button")` is the button in the second cell, `Locator(".cell").Locator("button").Nth(1)` is the second of all the buttons in any cell, and `Locator(".cell", new LocatorOptions { HasText = "b0" }).Locator("button")` filters the cells rather than the buttons.

`Has` and `HasNot` take a locator of their own and keep the elements that have, or do not have, a descendant it matches. That inner locator runs under each element the way a chained `Locator` call does: a CSS base is queried with `querySelectorAll` under the element, so it follows the chained-selector rule rather than Playwright's stricter one and may name ancestors outside the element as long as the match is inside it. A base for any other strategy, including the ones the `GetBy` methods build, cannot start from an element, so it is resolved over the frame before the steps run, its matches are passed into the same call, and each element starts from the ones inside it. The rest of the inner chain then runs per element, which makes `Has = page.Locator("button").Nth(1)` the element's second button rather than the page's. A descendant inside a shadow root counts when the inner locator pierces. Such a base adds its own resolution to the cost of the chain. An inner locator from another page or frame, or one Motus did not create, throws an `ArgumentException`, when the filter is written if that can be told then and otherwise when the locator is used.

The base selector resolves through its strategy, and an index written straight after it is applied to those matches directly. The remaining steps run in a single `Runtime.callFunctionOn` that receives every current match as an argument and returns the elements that are left, which `Runtime.getProperties` reads back. A chain therefore costs the base query's two round trips plus two, however long it is and however many elements each step matches, and a single selector with or without an index costs the base query alone. Chromium refuses a call with more than about 118,000 arguments, so more than 50,000 matches are passed in batches of up to 50,000: they are gathered into an array in the page, one batch per call, and the steps run on that array with the last batch. Such a set costs one round trip more for each batch beyond the first and one to create the array. A script error while the steps run, such as a chained selector that is not valid CSS, fails the read at once with a `MotusException` carrying the page's message, rather than being retried until the timeout as an element that has not appeared yet. When a step leaves nothing, the call returns that step's position and how many elements went into it instead, which is what lets the not-found message tell a parent that matched nothing from a parent that matched while nothing under it did.

A descendant query lists each match's descendants in document order, match by match, and a walk up lists each match's ancestor in the order of the matches. A query that pierces shadow roots, which is the default, lists the elements in a match's own tree first and those inside each shadow root under it after them, root by root, so an element inside a shadow root comes after a later element outside it. An element reached more than once, from nested parents or from siblings that share a parent, keeps its first position. That is the order an index counts in, and outside shadow roots it is the order Playwright uses.

Every read of a locator goes through the same resolution. An action uses the first remaining element, and `CountAsync`, `AllTextContentsAsync`, `AllInnerTextsAsync`, `ElementHandlesAsync` and the assertions built on them see all of them, so a count always describes what an action would reach.

Descendant selectors are CSS, with or without the `css=` prefix, because the page runs them with `querySelectorAll`. A locator with a selector for another strategy chained into it, such as `Locator("text=...")` or `Locator("xpath=...")`, throws a `NotSupportedException` that names the selector as soon as it is used, rather than sending the page a selector that cannot parse and waiting out a timeout. To match by text under another locator, chain a CSS selector and pass `HasText`.

### On Firefox

Every strategy that runs a query in the page (CSS, XPath, text, test id, and the `GetBy*` factories other than `GetByRole`) resolves on Firefox the same as on Chromium, and so do chained, parent and filtered locators, the locator actions and queries, and the assertions. Two actions are the exception, for reasons outside the locator: `ScreenshotAsync` captures through a page screenshot, which has no WebDriver BiDi translation yet, and `DblClickAsync` reaches the page as two single clicks. The element handles the strategies return are named by WebDriver BiDi shared ids; see [Transport and Protocol](transport-and-protocol.md) for how the CDP-shaped calls are translated.

Three things need the accessibility tree, which WebDriver BiDi does not expose: `GetByRole` and `role=` selectors, the `_node` selector behind `LocatorByBackendNodeId`, and the `ToHaveAccessibleNameAsync` and `ToHaveRoleAsync` assertions. On Firefox each throws a `NotSupportedException` straight away that says so, rather than waiting out its timeout.

A Firefox page does not report the frames inside it yet, so `page.Frames` holds only the main frame and there is no `IFrame` to build a locator on for an `<iframe>`.

### TestId Strategy

`TestIdSelectorStrategy` accepts a configurable attribute name in its constructor (default `"data-testid"`). The `StrategyName` property returns the configured attribute name, so registering the strategy with a different attribute (for example, `"data-cy"`) also changes the prefix used in selector strings.

Resolution builds a CSS attribute selector of the form `[attr="value"]` and, when `pierceShadow` is true, runs it through a recursive `queryShadow` JavaScript function that calls `querySelectorAll('*')` on every discovered shadow root. When `pierceShadow` is false, it falls back to a plain `document.querySelectorAll` call.

`GenerateSelector` reads the configured attribute from the element and returns `attributeName=value`, or `null` if the attribute is absent.

### Role Strategy

`RoleSelectorStrategy` uses the Chrome DevTools Protocol Accessibility domain. It calls `Accessibility.enable` once per page session (tracked with a `volatile bool` field), then calls `Accessibility.queryAXTree` with the extracted role and optional accessible name. Because the CDP accessibility tree already spans shadow boundaries natively, the `pierceShadow` parameter has no additional effect.

Selector syntax supports an optional name filter using bracket notation:

```
role=button[name="Submit"]
```

Parsing is implemented in `ParseRoleSelector(ReadOnlySpan<char>)` without regular expressions. It strips the `role=` prefix, slices at the first `[`, then checks for a `name=` attribute. Quoted names are extracted by skipping the leading `"` and the trailing `"]` pair, so a quoted name may itself contain quotes and brackets. Unquoted names are extracted by slicing to the first `]`. Nodes with `Ignored: true` or no `BackendDOMNodeId` are skipped. Each matching node is resolved to an `ElementHandle` via `DOM.resolveNode`.

The query matches the browser's own spelling of a role. Chromium spells the ARIA `img` role as `image`, so the strategy queries `image` first for either spelling and falls back to `img` when that finds nothing.

`GenerateSelector` evaluates an inline JavaScript function that checks the explicit `role` attribute first, then infers semantic roles from tag name and `type` attribute (for example, `<button>` maps to `button`, `<a href>` maps to `link`, `<input type="checkbox">` maps to `checkbox`). If a role is found it appends the accessible name using `aria-label` or trimmed `textContent`, formatted as `role=button[name="Submit"]`.

### Text Strategy

`TextSelectorStrategy` matches exactly like `GetByText`, through the same page-side matcher, so the two cannot drift apart. The selector has two forms:

- **Loose** (default): `text=Save` matches like `GetByText("Save")`, a case-insensitive substring of the element's text.
- **Exact**: `text="Save"`, with the text in double quotes, matches like `GetByText("Save", exact: true)`, the whole text compared case-sensitively. Everything between the outer quotes is taken literally, so `text=""Hi""` matches an element whose text is `"Hi"`, quotes included.

Both forms collapse runs of whitespace and trim the ends of both texts before comparing. An element's text leaves out the content of `script`, `style`, `noscript` and `template` elements, nothing in the document head ever matches, and an `input` of type `button`, `submit` or `reset` is matched by its value.

Only the innermost element holding the text matches: an element whose text matches, none of whose children's text does. The text of an element includes the text of everything inside it, so without this rule every ancestor of the element, up to `<html>`, would match as well and come first in document order, and an action would land on the outermost of them. With it, `text=Save` on `<div><button>Save</button></div>` finds the button alone, and `text=Hello World` on `<p>Hello <b>World</b></p>` finds the `p`, the one element holding all of it.

Text that is empty or only whitespace matches nothing, since every element would otherwise hold it.

When `pierceShadow` is true, the matcher walks every element in the document and in each open shadow root, after the root's host, and a host's text includes its shadow root's text. When `pierceShadow` is false, shadow roots are neither walked nor counted as text.

`GenerateSelector` produces a selector only for an element that a text selector would find on its own. It reads the element's text (or a value button's value) the way the matcher does, and returns `null` when that is empty or longer than 100 characters, or when the element is not the innermost one holding it: for `<div><span>Save</span></div>`, the `div` gets no text selector because `text=Save` finds the `span`. It returns the loose form when that finds this element and no other, and otherwise the exact form when that does, so `Save` beside `Save all` or `SAVE` generates `text="Save"`. Text that starts and ends with a double quote always takes the exact form, since the loose form would read as quoted. When neither form is unique, it returns `null`.

The recorder and the page object emitter write a generated text selector as `Locator("text=...")`, which resolves exactly as the matching `GetByText` call does. Repair suggestions from `motus check-selectors` turn it into that call: `GetByText("Save")` for the loose form and `GetByText("Save", exact: true)` for the exact one.

### CSS Strategy

`CssSelectorStrategy` delegates entirely to the browser's native CSS engine. When `pierceShadow` is true, an inline `queryShadow` JavaScript function calls `querySelectorAll('*')` on every element in the tree, then recurses into any `shadowRoot`. When `pierceShadow` is false, it calls `document.querySelectorAll` directly.

`GenerateSelector` evaluates an inline JavaScript function that builds a selector from the element upward. An element with an `id` gets `#id` on its own, with no prefix. Otherwise each element on the way up is written as its tag with its class names (for example, `div.container.active`), or, without classes, as its tag with `:nth-of-type` when it has siblings of the same tag; the walk stops at the first ancestor with an `id`, written as `#id`, or at `document.body`. That result is prefixed with `css=`.

### XPath Strategy

`XPathSelectorStrategy` calls `document.evaluate` with `XPathResult.ORDERED_NODE_SNAPSHOT_TYPE` and collects results with `snapshotItem`. XPath cannot traverse shadow DOM boundaries; this is a language-level constraint and not a limitation of the strategy implementation. The `pierceShadow` parameter is accepted for interface compatibility but ignored.

`GenerateSelector` walks from the element to `document.body`, building path segments as `/tagName[n]` using sibling index, resulting in expressions such as `xpath=/html/body/div[2]/button[1]`.

### Selector Inference for Recording and Codegen

The recorder ranks all registered strategies by `Priority` descending using `GetAllByPriority()`. For each element, it calls `GenerateSelector` on each strategy in priority order, skipping any that return `null`. The first candidate is then verified for uniqueness by calling `ResolveAsync` and checking that exactly one element is returned. If the candidate is not unique, the next strategy in priority order is tried. CSS is the final fallback. A unique match is only the right match when the strategy generated the selector from an element the selector finds, which is why the text strategy declines an element whose text sits in a child.

While recording, inference runs after the page has handled the action, by which time the page's handlers may have relabeled or restyled the element. The built-in strategies build their selectors with a single in-page function of the element (the internal `IInPageSelectorGenerator`), and the recorder script runs those functions on the event's target in the capture phase, before the page's handlers. When a strategy's selector from the event differs from the one it generates at inference, the recorder takes the one from the event, provided the strategy's current selector resolves to exactly the target and the selector from the event resolves to no other element. When that fails but the two selectors read the element the same way and differ only in a form the strategy chose by looking at other elements (`IInPageSelectorGenerator.ReadsAlike`), such as the loose and quoted forms of one text, the action changed only the page around the element, and the current selector gets the ordinary uniqueness check. See [Recording and Codegen](../guides/recording-and-codegen.md#the-element-as-it-was-when-you-acted).

The `ISelectorStrategy` interface contract for `GenerateSelector` is:

```csharp
Task<string?> GenerateSelector(IElementHandle element, CancellationToken ct = default);
```

---

## Assertion Engine

### Expect Static Class

`Expect` is the entry point for all assertions. It provides three factory overloads:

```csharp
public static class Expect
{
    public static LocatorAssertions That(ILocator locator);
    public static PageAssertions     That(IPage page);
    public static ResponseAssertions That(IResponse response);
}
```

Each overload downcasts the abstraction to its concrete type and returns the appropriate assertions object. Assertions are only available in-process; the downcasts are safe because all Motus implementations are internal to the library.

### AssertionRetryHelper Polling Loop

`AssertionRetryHelper.RetryUntilAsync` is the shared retry mechanism used by `LocatorAssertions` and `PageAssertions`. It is internal to the `Motus.Assertions` namespace.

Behavior:

- **Polling interval**: 100 ms (constant `PollingIntervalMs`).
- **Default timeout**: resolved by `ResolveTimeout(int?)`. A per-call timeout from `AssertionOptions.Timeout` takes precedence. If no per-call timeout is supplied, it falls back to the value at `MotusConfigLoader.Config.Assertions?.Timeout`, and if that is also absent, uses 10,000 ms.
- A linked `CancellationTokenSource` is created from the caller's token and cancelled after the timeout via `CancelAfter`.
- On each iteration, if the condition delegate returns `(passed: true, actual)`, the assertion returns successfully.
- **Transient error handling**: the following exception types are caught and retried rather than propagated: `InvalidOperationException` (evaluation failures), `MotusProtocolException` (CDP command errors such as stale context), `MotusTargetClosedException` (target navigated away), and `TimeoutException` (inner operation timeouts). `OperationCanceledException` is not caught here and rethrows to the outer handler.
- When the timeout elapses, `OperationCanceledException` is caught and rethrown as `MotusAssertionException` with full diagnostic context. The one exception is a poll that never evaluated the condition because the browser was lost: the error that reported the loss propagates instead, so `BrowserFailure.IsBrowserLost` can recognize it.

### Element absence

`LocatorAssertions` decides what a locator that matches nothing means before the helper sees a result. Each assertion passes a `whenAbsent` value to its private `RetryAsync`, which catches `ElementNotFoundException` from the condition and turns it into a poll result with `<element not found>` as the received value:

- `whenAbsent: false` (`ToBeVisibleAsync`): absence means the condition does not hold. The assertion keeps polling for the element to appear, and `Not.ToBeVisibleAsync` passes at once.
- `whenAbsent: true` (`ToBeHiddenAsync`): absence means the condition holds. The assertion passes at once, and `Not.ToBeHiddenAsync` keeps polling for a visible element.
- `whenAbsent: null` (every other element assertion): absence answers nothing. The result reported is the assertion's own polarity, so the helper's negation comes out unsatisfied for both forms and the poll repeats until the element appears or the timeout elapses. This follows Playwright: `Not.ToHaveTextAsync("x")` on a missing element fails rather than passing.
- `ToBeAttachedAsync`, `ToBeDetachedAsync`, and `ToHaveCountAsync` count matches instead of resolving one element, so a missing element is simply a count of zero.

| Assertion | Nothing matches | `Not` form, nothing matches |
|---|---|---|
| `ToBeVisibleAsync` | waits | passes |
| `ToBeHiddenAsync` | passes | waits |
| `ToBeAttachedAsync` | waits | passes |
| `ToBeDetachedAsync` | passes | waits |
| `ToHaveCountAsync(0)` | passes | waits |
| `ToHaveCountAsync(n > 0)` | waits | passes |
| All other locator assertions | waits | waits |

A wait that runs out fails with `MotusAssertionException` whose `Actual` is `<element not found>`.

### .Not Negation

All three assertion classes expose a `Not` property that returns a new instance of the same class with the `_negate` field flipped. The polarity is applied in `RetryUntilAsync` by inverting the `passed` result from the condition delegate before checking for success. Failure messages prefix the expected value with `"NOT "`.

```csharp
await Expect.That(locator).Not.ToBeVisibleAsync();
```

### LocatorAssertions Methods

All methods accept an optional `AssertionOptions? options` parameter and return `Task`.

| Method | Condition checked |
|---|---|
| `ToBeVisibleAsync` | Element is visible (`IsVisibleAsync`); a missing element is not visible |
| `ToBeHiddenAsync` | Element is hidden (`IsHiddenAsync`); a missing element is hidden |
| `ToBeEnabledAsync` | Element is enabled (`IsEnabledAsync`) |
| `ToBeDisabledAsync` | Element is disabled (`IsDisabledAsync`) |
| `ToBeCheckedAsync` | Checkbox or radio is checked (`IsCheckedAsync`) |
| `ToBeEditableAsync` | Element is editable (`IsEditableAsync`) |
| `ToBeEmptyAsync` | Element has no value or content (`IsEmptyAsync`) |
| `ToBeAttachedAsync` | At least one matching element exists in the DOM (`CountAsync > 0`); `MotusSelectorException` is treated as count = 0 |
| `ToBeDetachedAsync` | No matching elements exist in the DOM (`CountAsync == 0`); `MotusSelectorException` is treated as count = 0 |
| `ToHaveTextAsync(string)` | `textContent` equals expected (exact match) |
| `ToHaveTextAsync(Regex)` | `textContent` matches the regular expression |
| `ToContainTextAsync(string)` | `textContent` contains the expected substring (ordinal) |
| `ToHaveValueAsync(string)` | Input value equals expected |
| `ToHaveAttributeAsync(string, string)` | Named attribute equals expected value |
| `ToHaveClassAsync(string)` | Element has the specified CSS class name |
| `ToHaveCSSAsync(string, string)` | Computed style property equals expected value |
| `ToHaveCountAsync(int)` | Number of matched elements equals expected count |
| `ToHaveAccessibleNameAsync(string)` | Accessible name equals expected |
| `ToHaveRoleAsync(string)` | Accessible role equals expected |

### PageAssertions Methods

| Method | Condition checked |
|---|---|
| `ToHaveUrlAsync(string)` | Current page URL equals the string, or matches it as a glob over the whole URL when it contains `*` (via `Page.UrlMatchesWhole`, the same matcher `WaitForURLAsync` uses). A string without a scheme is resolved against the context's `BaseURL` first when one is set. There is no substring match. |
| `ToHaveTitleAsync(string)` | `document.title` equals expected (via `TitleAsync`) |
| `ToPassAccessibilityAuditAsync(Action<AccessibilityAssertionOptions>?, AssertionOptions?)` | No accessibility violations; see below |
| `ToMeetPerformanceBudgetAsync(AssertionOptions?)` | Every metric in the active performance budget is within its threshold |
| `ToHaveLcpBelowAsync`, `ToHaveFcpBelowAsync`, `ToHaveTtfbBelowAsync`, `ToHaveInpBelowAsync` (`double thresholdMs, AssertionOptions?`) | The metric was collected and is at or below the threshold in milliseconds |
| `ToHaveClsBelowAsync(double threshold, AssertionOptions?)` | Cumulative Layout Shift was collected and is at or below the threshold |

The performance assertions use the retry loop, refreshing the page's metrics on each poll; see [Performance Testing](../guides/performance-testing.md).

`ToPassAccessibilityAuditAsync` first checks `_page.LastAccessibilityAudit`. If no cached result exists (no audit hook has run), it runs an on-demand audit by calling `_page.RunAccessibilityAuditAsync` with the currently registered rules filtered by `SkippedRules`. Violations are then filtered by `SkippedRules` and by `IncludeWarnings` on `AccessibilityAssertionOptions`. When `IncludeWarnings` is true (the default), `Error` and `Warning` violations are considered; when it is false, only `AccessibilityViolationSeverity.Error` violations are. This assertion does not use the retry loop; it evaluates once and throws immediately on failure.

`PageAssertions.Not` inverts the check: `Not.ToPassAccessibilityAuditAsync` asserts that at least one violation exists.

### ResponseAssertions Methods

`ResponseAssertions` does not use the retry loop. Both methods evaluate synchronously and throw immediately.

| Method | Condition checked |
|---|---|
| `ToBeOkAsync()` | `IResponse.Ok` is true (status in range 200-299) |
| `ToHaveStatusAsync(int)` | `IResponse.Status` equals the exact expected code |

### MotusAssertionException Detail

When an assertion fails (either after timeout or immediately for response assertions), a `MotusAssertionException` is thrown. The exception captures:

- `expected` - the expected value or condition description, prefixed with `"NOT "` when negated
- `actual` - the last observed value from the condition delegate (or the response status as a string)
- `selector` - the locator's selector string, or `null` for page and response assertions
- `pageUrl` - the current page URL at the time of failure, or the response URL for response assertions
- `assertionTimeout` - the `TimeSpan` of the configured timeout; `TimeSpan.Zero` for immediately-evaluated assertions
- `message` - a human-readable summary including all of the above, unless overridden by `AssertionOptions.Message`

### Action timeouts

A locator action does not use the assertion retry loop. Before it acts, it waits for its element in passes: each pass resolves the locator and then runs the checks that action needs, in a fixed order. A check that fails ends the pass, and the next pass starts from resolution after 100 ms, so an element that changes while the action waits is found again rather than acted on stale.

| Check, as reported in `FailedCheckName` | Fails when | `ElementState` |
|---|---|---|
| `resolve` | The locator matches nothing yet | `null` |
| `visible` | The element has `display: none`, `visibility: hidden`, an opacity of 0, or zero width or height | `element was found but is not visible (display:none, visibility:hidden, zero size, or opacity:0)` |
| `enabled` | The element is `disabled` or has `aria-disabled="true"` | `element was found but is disabled` |
| `editable` | The element is not `contenteditable`, not `role="textbox"`, and not an `input` or `textarea` that is enabled and not read-only | `element was found but is not editable` |
| `scrollIntoView` | The element was scrolled toward the viewport and its center is still outside it | `element was scrolled toward the viewport but its center is still outside it` |
| `stable` | The element's box moved by 2 px or more, summed across x, y, width and height, between two measurements 50 ms apart | `element was located but kept drifting (last measured drift: {drift}px across x/y/width/height over 50ms)`, with the drift to one decimal place |
| `receivesEvents` | The topmost element at the element's center point is neither the element, inside it, inside its parent, nor transparent to pointer events | `element was found but is covered at its center point by <{tag}> which intercepts pointer events`, where the tag carries the covering element's `#id` or up to two of its classes |

Which checks run depends on the action:

| Action | Checks after `resolve` |
|---|---|
| `ClickAsync`, `DblClickAsync`, `TapAsync`, and the click that `CheckAsync`, `UncheckAsync` and `SetCheckedAsync` make | `visible`, `enabled`, `scrollIntoView`, `stable`, `receivesEvents` |
| `HoverAsync` | `visible`, `scrollIntoView`, `stable`, `receivesEvents` |
| `FillAsync`, `ClearAsync`, `TypeAsync` | `visible`, `enabled`, `editable` |
| `PressAsync`, `SelectOptionAsync`, `SetInputFilesAsync` | `visible`, `enabled` |
| `ScreenshotAsync` | `visible` |
| `FocusAsync`, `ScrollIntoViewIfNeededAsync` | none |

`CheckAsync`, `UncheckAsync` and `SetCheckedAsync` first wait for `visible` and `enabled`, read the current state, and run the pointer checks only when a click is needed.

An action that runs out of time throws `ActionTimeoutException`, a `MotusTimeoutException`. Its members are:

- `TimeoutDuration` - the timeout the action ran with: the one passed to the call (for `TypeAsync` and `PressAsync`, the `Timeout` in `KeyboardTypeOptions` or `KeyboardPressOptions`), else the locator's `LocatorOptions.Timeout`, else `locator.timeout` from the configuration, else 30 seconds.
- `FailedCheckName` - the check the element kept failing. A check that failed stays the answer until a later pass gets past it, so a button that is found, visible and disabled reports `enabled` whatever instant the time ran out. When no check has failed that a later pass has not got past, it names the check in flight.
- `ElementState` - what the failed check found, as in the table above, or `null` when nothing failed or the failure was `resolve`.
- `Selector` - the selector the locator started from.
- `PageUrl` - the page's URL when the action gave up.

The message has this shape:

```
Actionability check '{FailedCheckName}' timed out after {milliseconds}ms for selector '{selector}'.
```

For a chained locator, the end names the whole chain instead, as in `... for Locator(".row").Nth(1).Locator("button").` When `ElementState` is set, it follows the message after a space, for example:

```
Actionability check 'enabled' timed out after 750ms for selector '#b'. element was found but is disabled
```

An action whose page closes while it waits does not time out. It throws `MotusTargetClosedException` with `TargetType` `"page"` and the page's target id, and the message `The page was closed while waiting for selector '{selector}' to be actionable.`, naming the chain in place of the selector for a chained locator.

`ILocator.WaitForAsync` is not an action and runs none of these checks. When it runs out of time it throws `WaitTimeoutException`, whose `Condition` is the state it waited for, whose `TimeoutDuration` is its timeout, and whose message reads `WaitForAsync('{state}') timed out for selector '{selector}'.`, naming the chain in place of the selector for a chained locator.

---

## Wait Conditions

`IWaitCondition` defines a custom named condition that a test waits for with `IPage.WaitForConditionAsync`.

```csharp
public interface IWaitCondition
{
    string ConditionName { get; }
    Task<bool> EvaluateAsync(IPage page, WaitConditionOptions? options = null);
}
```

`ConditionName` is the name passed to `WaitForConditionAsync`, for example `"animation-complete"`. `EvaluateAsync` is called repeatedly on a polling interval until it returns `true` or the configured timeout elapses. Passing `null` for `options` causes the engine to use its default polling interval and timeout.

Custom conditions are registered with the plugin system alongside custom selector strategies, following the same registry pattern.

---

## See Also

- `Motus.Abstractions/Plugins/ISelectorStrategy.cs` - full interface contract for custom selector strategies
- `Motus.Abstractions/Plugins/IWaitCondition.cs` - full interface contract for custom wait conditions
- `docs/architecture/overview.md` - plugin registration and extensibility model
- `docs/architecture/browser-lifecycle.md` - frame and page lifecycle relevant to selector resolution scope
- `docs/guides/frames-and-iframes.md` - frame-rooted locators from the caller's side
- `docs/architecture/transport-and-protocol.md` - how a frame reaches the session that owns it
