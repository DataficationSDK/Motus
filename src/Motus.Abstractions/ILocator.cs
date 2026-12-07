namespace Motus.Abstractions;

/// <summary>
/// Represents a way to find elements on a page. Locators are strict by default and will throw if multiple elements match.
/// </summary>
public interface ILocator
{
    // --- Actions ---

    /// <summary>
    /// Clicks the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <remarks>
    /// The element is scrolled into view first, in the page, in any scrollable container around it,
    /// and in the frames it sits in, then has to be visible, enabled, settled, and receiving events
    /// at its center before the click. An element already in view is not scrolled. The same holds
    /// for every action that points at the element: double-click, hover, tap, check, and uncheck.
    /// </remarks>
    Task ClickAsync(double? timeout = null);

    /// <summary>
    /// Clicks the element with a specific mouse button, or with modifier keys held.
    /// </summary>
    /// <param name="options">The button to press, and the modifier keys the page sees held.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <remarks>
    /// This runs the same actionability checks as <see cref="ClickAsync(double?)"/>: the element is
    /// scrolled into view, and has to be visible, enabled, settled, and receiving events before the
    /// button goes down. Assembling
    /// the same click from a bounding box and <see cref="IMouse.ClickAsync"/> skips every one of
    /// them, which is why a right-click or a modified click belongs here rather than at the caller.
    /// </remarks>
    Task ClickAsync(MouseButtonOptions options, double? timeout = null);

    /// <summary>
    /// Double-clicks the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task DblClickAsync(double? timeout = null);

    /// <summary>
    /// Checks the element (checkbox or radio button).
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <remarks>
    /// Does nothing when the element is already checked. Otherwise it is clicked the way
    /// <see cref="ClickAsync(double?)"/> clicks, and its state is read back. The element can be a
    /// checkbox, a radio button, an element whose ARIA role is checkable (read through
    /// <c>aria-checked</c>), or a <c>label</c> for one of those.
    /// </remarks>
    /// <exception cref="MotusException">
    /// The element has no checked state, or the click left it unchecked, for example because a
    /// handler cancelled the click.
    /// </exception>
    Task CheckAsync(double? timeout = null);

    /// <summary>
    /// Unchecks the element (checkbox).
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <remarks>
    /// Does nothing when the element is already unchecked, and otherwise clicks it and reads the
    /// state back, as <see cref="CheckAsync"/> does.
    /// </remarks>
    /// <exception cref="MotusException">
    /// The element has no checked state, is a checked radio button, which a click cannot uncheck,
    /// or the click left it checked.
    /// </exception>
    Task UncheckAsync(double? timeout = null);

    /// <summary>
    /// Sets the checked state of a checkbox or radio button.
    /// </summary>
    /// <param name="checked">Whether to check or uncheck the element.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <remarks>
    /// The same as <see cref="CheckAsync"/> or <see cref="UncheckAsync"/>, including the exceptions
    /// they throw.
    /// </remarks>
    Task SetCheckedAsync(bool @checked, double? timeout = null);

    /// <summary>
    /// Fills the element with the specified text. Clears existing content first.
    /// </summary>
    /// <param name="value">The text to fill.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task FillAsync(string value, double? timeout = null);

    /// <summary>
    /// Clears the input field.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task ClearAsync(double? timeout = null);

    /// <summary>
    /// Types text character by character into the element.
    /// </summary>
    /// <remarks>
    /// Characters are typed as <see cref="IKeyboard.TypeAsync"/> types them.
    /// </remarks>
    /// <param name="text">The text to type.</param>
    /// <param name="options">Typing options.</param>
    Task TypeAsync(string text, KeyboardTypeOptions? options = null);

    /// <summary>
    /// Presses a key on the element.
    /// </summary>
    /// <remarks>
    /// The element is focused first and only has to be visible and enabled, not editable, so
    /// pressing Enter or Space on a button activates it. Key names follow <see cref="IKeyboard.PressAsync"/>.
    /// </remarks>
    /// <param name="key">The key to press.</param>
    /// <param name="options">Press options.</param>
    Task PressAsync(string key, KeyboardPressOptions? options = null);

    /// <summary>
    /// Focuses the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task FocusAsync(double? timeout = null);

    /// <summary>
    /// Hovers over the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task HoverAsync(double? timeout = null);

    /// <summary>
    /// Selects options in a select element by value.
    /// </summary>
    /// <param name="values">The option values to select.</param>
    /// <returns>The selected option values.</returns>
    Task<IReadOnlyList<string>> SelectOptionAsync(params string[] values);

    /// <summary>
    /// Selects options in a select element by value, waiting no longer than the given timeout.
    /// </summary>
    /// <param name="values">The option values to select.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The selected option values.</returns>
    /// <remarks>
    /// The timeout has no default here, so a call that passes only values still binds to the
    /// <c>params</c> overload above and means the same thing it always did.
    /// </remarks>
    Task<IReadOnlyList<string>> SelectOptionAsync(string[] values, double? timeout);

    /// <summary>
    /// Sets the files for a file input element.
    /// </summary>
    /// <param name="files">The files to set.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task SetInputFilesAsync(IEnumerable<FilePayload> files, double? timeout = null);

    /// <summary>
    /// Taps the element (for touch-enabled devices).
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task TapAsync(double? timeout = null);

    /// <summary>
    /// Scrolls the element into view.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <remarks>
    /// An element already wholly inside the viewport and inside every container that clips it is
    /// left where it is; otherwise it is scrolled to the center, instantly, whatever the page's
    /// <c>scroll-behavior</c>. Pointer actions such as <see cref="ClickAsync(double?)"/> do this on
    /// their own, so calling it first is not needed.
    /// </remarks>
    Task ScrollIntoViewIfNeededAsync(double? timeout = null);

    /// <summary>
    /// Takes a screenshot of the element.
    /// </summary>
    /// <param name="options">Screenshot options.</param>
    /// <returns>The screenshot as a byte array.</returns>
    Task<byte[]> ScreenshotAsync(ScreenshotOptions? options = null);

    /// <summary>
    /// Dispatches an event on the element.
    /// </summary>
    /// <param name="type">The event type (e.g. "click").</param>
    /// <param name="eventInit">Optional event initialization properties.</param>
    Task DispatchEventAsync(string type, object? eventInit = null);

    /// <summary>
    /// Evaluates a JavaScript expression with the matching element bound as <c>this</c>. Use a
    /// <c>function() { ... this ... }</c> literal to access the element. Arrow functions cannot use
    /// <c>this</c> as the element; for arrow-style <c>el =&gt; el.foo</c>, use
    /// <see cref="EvaluateWithElementAsync{T}(string, object?)"/> instead.
    /// </summary>
    /// <typeparam name="T">The expected return type.</typeparam>
    /// <param name="expression">A function literal whose <c>this</c> is the element.</param>
    /// <param name="arg">Optional argument passed as the function's first parameter.</param>
    /// <returns>The result of the evaluation.</returns>
    Task<T> EvaluateAsync<T>(string expression, object? arg = null);

    /// <summary>
    /// Evaluates a JavaScript expression with the matching element passed as the first argument to
    /// the function. Matches the Playwright convention: <c>el =&gt; el.foo</c> receives the element
    /// as <c>el</c>. When <paramref name="arg"/> is supplied it becomes the function's second argument.
    /// </summary>
    /// <typeparam name="T">The expected return type.</typeparam>
    /// <param name="pageFunction">An arrow or function literal that accepts the element as its first parameter.</param>
    /// <param name="arg">Optional value passed as the function's second parameter.</param>
    /// <returns>The result of the evaluation.</returns>
    Task<T> EvaluateWithElementAsync<T>(string pageFunction, object? arg = null);

    // --- Queries ---

    /// <summary>
    /// Returns the text content of the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The text content.</returns>
    Task<string?> TextContentAsync(double? timeout = null);

    /// <summary>
    /// Returns the inner text of the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The inner text.</returns>
    Task<string> InnerTextAsync(double? timeout = null);

    /// <summary>
    /// Returns the inner HTML of the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The inner HTML markup.</returns>
    Task<string> InnerHTMLAsync(double? timeout = null);

    /// <summary>
    /// Returns the value of the specified attribute.
    /// </summary>
    /// <param name="name">The attribute name.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The attribute value, or null.</returns>
    Task<string?> GetAttributeAsync(string name, double? timeout = null);

    /// <summary>
    /// Returns the input value of the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The input value.</returns>
    Task<string> InputValueAsync(double? timeout = null);

    /// <summary>
    /// Returns the bounding box of the element.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The bounding box, or null if the element is not visible.</returns>
    Task<BoundingBox?> BoundingBoxAsync(double? timeout = null);

    /// <summary>
    /// Returns the number of elements matching the locator.
    /// </summary>
    /// <remarks>
    /// The count covers the same elements an action could reach, with every index and filter in
    /// the chain applied, so a locator ending in <see cref="Nth(int)"/>, <see cref="First"/> or
    /// <see cref="Last"/> counts 1, or 0 when the index is out of range. It does not wait.
    /// </remarks>
    /// <returns>The count of matching elements.</returns>
    Task<int> CountAsync();

    /// <summary>
    /// Returns all inner texts of matching elements.
    /// </summary>
    /// <returns>A list of inner text values.</returns>
    Task<IReadOnlyList<string>> AllInnerTextsAsync();

    /// <summary>
    /// Returns all text contents of matching elements.
    /// </summary>
    /// <returns>A list of text content values.</returns>
    Task<IReadOnlyList<string>> AllTextContentsAsync();

    // --- State queries ---

    /// <summary>
    /// Returns whether the element is checked.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>True if the element is checked.</returns>
    Task<bool> IsCheckedAsync(double? timeout = null);

    /// <summary>
    /// Returns whether the element is disabled.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>True if the element is disabled.</returns>
    Task<bool> IsDisabledAsync(double? timeout = null);

    /// <summary>
    /// Returns whether the element is editable.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>True if the element is editable.</returns>
    Task<bool> IsEditableAsync(double? timeout = null);

    /// <summary>
    /// Returns whether the element is enabled.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>True if the element is enabled.</returns>
    Task<bool> IsEnabledAsync(double? timeout = null);

    /// <summary>
    /// Returns whether the element is hidden.
    /// </summary>
    /// <remarks>
    /// The answer is immediate rather than waited for. A locator that matches nothing counts as
    /// hidden, so this returns <see langword="true"/> instead of throwing.
    /// </remarks>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>True if the element is hidden or no element matches.</returns>
    Task<bool> IsHiddenAsync(double? timeout = null);

    /// <summary>
    /// Returns whether the element is visible.
    /// </summary>
    /// <remarks>
    /// The answer is immediate rather than waited for. A locator that matches nothing counts as
    /// not visible, so this returns <see langword="false"/> instead of throwing. To wait for an
    /// element to appear, use <see cref="WaitForAsync"/> or a visibility assertion.
    /// </remarks>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>True if the element is visible; false if it is hidden or no element matches.</returns>
    Task<bool> IsVisibleAsync(double? timeout = null);

    // --- Filtering and chaining ---

    /// <summary>
    /// Returns a locator for the first of the elements this locator matches.
    /// </summary>
    /// <remarks>
    /// The index applies where it is written in the chain: <c>Locator(".row").First.Locator("td")</c>
    /// is every cell of the first row, while <c>Locator(".row").Locator("td").First</c> is the first
    /// cell of any row. See <see cref="Nth(int)"/>.
    /// </remarks>
    ILocator First { get; }

    /// <summary>
    /// Returns a locator for the last of the elements this locator matches.
    /// </summary>
    /// <remarks>
    /// The index applies where it is written in the chain, as described for <see cref="Nth(int)"/>.
    /// </remarks>
    ILocator Last { get; }

    /// <summary>
    /// Returns a locator for the element at a zero-based index among the elements this locator
    /// matches.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The index counts the matches of the chain as written up to this call, and later calls work
    /// from the element it picks. <c>Locator(".cell").Nth(1).Locator("button")</c> is the button
    /// in the second cell; <c>Locator(".cell").Locator("button").Nth(1)</c> is the second of every
    /// button in any cell. Another index after this one picks from what this one left, so
    /// <c>Nth(1).First</c> is the same element as <c>Nth(1)</c>.
    /// </para>
    /// <para>
    /// -1 picks the last match. Any other index outside the matches matches nothing: actions wait
    /// for an element to appear and <see cref="CountAsync"/> returns 0. Elements found through a
    /// chained <see cref="Locator(string, LocatorOptions?)"/> are counted in the order described
    /// there.
    /// </para>
    /// </remarks>
    /// <param name="index">The zero-based index, or -1 for the last match.</param>
    /// <returns>A locator for the nth element.</returns>
    ILocator Nth(int index);

    /// <summary>
    /// Narrows the elements this locator matches to those satisfying the specified options.
    /// </summary>
    /// <remarks>
    /// The filter applies where it is written in the chain, to the matches of the chain up to this
    /// call, and a filter added to an already filtered locator applies on top of the earlier one.
    /// <see cref="LocatorOptions.HasText"/> keeps the elements whose text content contains the text.
    /// <see cref="LocatorOptions.Has"/> keeps the elements that have a descendant the inner locator
    /// matches, and <see cref="LocatorOptions.HasNot"/> the elements that have none; the inner
    /// locator is resolved under each element the way a chained <see cref="Locator(string, LocatorOptions?)"/>
    /// call is. When several are set, an element has to satisfy all of them.
    /// <see cref="LocatorOptions.Timeout"/> sets the default timeout for the locator returned.
    /// <see cref="LocatorOptions.PierceShadow"/> applies to the selector and the chained queries
    /// written so far and to any chained after this call.
    /// </remarks>
    /// <param name="options">Filter options.</param>
    /// <returns>A filtered locator.</returns>
    /// <exception cref="ArgumentException">
    /// <see cref="LocatorOptions.Has"/> or <see cref="LocatorOptions.HasNot"/> is a locator from
    /// another page or frame, or one that Motus did not create.
    /// </exception>
    ILocator Filter(LocatorOptions? options = null);

    /// <summary>
    /// Creates a locator for elements found under each element this locator matches, matching
    /// Playwright's semantics for chained locators.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The selector is a CSS selector, queried with <c>querySelectorAll</c> under each element the
    /// chain so far matches. The results are flattened in that order (each element's descendants
    /// in document order, element by element) with an element that is found more than once kept
    /// at its first position, and that is the order <see cref="Nth(int)"/>, <see cref="First"/>
    /// and <see cref="Last"/> count in. When the query walks into shadow roots, the descendants in
    /// an element's own tree come first and those inside each shadow root under it follow. Parents
    /// found via non-CSS strategies such as <c>xpath=</c>, <c>role=</c>, <c>text=</c>, or
    /// <c>data-testid=</c> participate normally because the parent elements are resolved before
    /// the descendant query runs.
    /// </para>
    /// <para>
    /// Only CSS can be chained, with or without the <c>css=</c> prefix. A locator that has a
    /// selector for another strategy chained into it, such as <c>text=Save</c>, throws a
    /// <see cref="NotSupportedException"/> when it is used. To match by text under another
    /// locator, chain a CSS selector and pass <see cref="LocatorOptions.HasText"/>.
    /// </para>
    /// <para>
    /// Pass <c>".."</c> (or <c>"../.."</c>, <c>"../../.."</c>) to walk up to an ancestor of each
    /// match through <c>parentElement</c>, optionally followed by a CSS selector to query under
    /// it, as in <c>"../button"</c>. The walk can come anywhere in a chain, including after a
    /// descendant selector, and an ancestor reached from several matches counts once.
    /// </para>
    /// <para>
    /// The options apply to this call only. <see cref="LocatorOptions.HasText"/>,
    /// <see cref="LocatorOptions.Has"/> and <see cref="LocatorOptions.HasNot"/> filter the
    /// elements this call finds, not the elements the chain matched before it, and
    /// <see cref="LocatorOptions.PierceShadow"/> decides whether this query walks into shadow
    /// roots; when it is unset the query inherits the setting from the chain before it.
    /// <see cref="LocatorOptions.Timeout"/> sets the default timeout for the locator returned.
    /// </para>
    /// </remarks>
    /// <param name="selector">The CSS selector for descendant elements, or a <c>".."</c>/<c>"../.."</c> chain to navigate to ancestors.</param>
    /// <param name="options">Options for this step of the chain.</param>
    /// <returns>A child locator.</returns>
    ILocator Locator(string selector, LocatorOptions? options = null);

    // --- Waiting ---

    /// <summary>
    /// Waits for the element to satisfy the specified state.
    /// </summary>
    /// <param name="state">The desired element state.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task WaitForAsync(ElementState? state = null, double? timeout = null);

    // --- Element handle ---

    /// <summary>
    /// Resolves the locator to the first matching DOM element handle.
    /// </summary>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The element handle.</returns>
    Task<IElementHandle> ElementHandleAsync(double? timeout = null);

    /// <summary>
    /// Resolves the locator to all matching DOM element handles.
    /// </summary>
    /// <returns>A list of element handles.</returns>
    Task<IReadOnlyList<IElementHandle>> ElementHandlesAsync();
}
