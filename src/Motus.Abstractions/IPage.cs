using System.Text.RegularExpressions;

namespace Motus.Abstractions;

/// <summary>
/// Represents a single browser page (tab). Provides methods for navigation, interaction, evaluation, and more.
/// </summary>
public interface IPage : IAsyncDisposable
{
    // --- Properties ---

    /// <summary>
    /// Gets the browser context that owns this page.
    /// </summary>
    IBrowserContext Context { get; }

    /// <summary>
    /// Gets the main frame of the page.
    /// </summary>
    IFrame MainFrame { get; }

    /// <summary>
    /// Gets all frames in the page, including the main frame, in the order they attached.
    /// </summary>
    /// <remarks>
    /// For frames that share a parent, attach order is the order their elements appear in the page,
    /// unless the page inserted one later, in which case it goes on the end.
    /// </remarks>
    IReadOnlyList<IFrame> Frames { get; }

    /// <summary>
    /// Gets the current URL of the page.
    /// </summary>
    string Url { get; }

    /// <summary>
    /// Gets the keyboard input handler.
    /// </summary>
    IKeyboard Keyboard { get; }

    /// <summary>
    /// Gets the mouse input handler.
    /// </summary>
    IMouse Mouse { get; }

    /// <summary>
    /// Gets the touchscreen input handler.
    /// </summary>
    ITouchscreen Touchscreen { get; }

    /// <summary>
    /// Gets the video recorder for this page, or null if video recording is not enabled.
    /// </summary>
    IVideo? Video { get; }

    /// <summary>
    /// Gets whether the page has been closed.
    /// </summary>
    bool IsClosed { get; }

    /// <summary>
    /// Gets the viewport size, or null if no viewport is set.
    /// </summary>
    ViewportSize? ViewportSize { get; }

    // --- Events ---

    /// <summary>
    /// Raised when the page closes.
    /// </summary>
    event EventHandler? Close;

    /// <summary>
    /// Raised when a console message is logged.
    /// </summary>
    event EventHandler<ConsoleMessageEventArgs>? Console;

    /// <summary>
    /// Raised when a JavaScript dialog is opened.
    /// </summary>
    event EventHandler<DialogEventArgs>? Dialog;

    /// <summary>
    /// Raised when a download is started.
    /// </summary>
    event EventHandler<IDownload>? Download;

    /// <summary>
    /// Raised when a file chooser is opened.
    /// </summary>
    event EventHandler<IFileChooser>? FileChooser;

    /// <summary>
    /// Raised when an uncaught exception occurs in the page.
    /// </summary>
    event EventHandler<PageErrorEventArgs>? PageError;

    /// <summary>
    /// Raised when this page opens another one, through <c>window.open</c> or a link with
    /// <c>target="_blank"</c>. The new page is also in <see cref="IBrowserContext.Pages"/>.
    /// </summary>
    /// <remarks>
    /// The page handed over is ready to be driven: its domains are enabled and its frame tree is
    /// read, so a handler can navigate it, wait on it, or close it without any further step. It
    /// may still be on <c>about:blank</c> at that moment, since the browser opens the tab before
    /// the document it was asked for arrives, so wait on the page rather than reading its URL
    /// straight away.
    /// </remarks>
    event EventHandler<IPage>? Popup;

    /// <summary>
    /// Raised when a network request is made.
    /// </summary>
    event EventHandler<RequestEventArgs>? Request;

    /// <summary>
    /// Raised when a network request fails.
    /// </summary>
    event EventHandler<RequestEventArgs>? RequestFailed;

    /// <summary>
    /// Raised when a network request finishes.
    /// </summary>
    event EventHandler<RequestEventArgs>? RequestFinished;

    /// <summary>
    /// Raised when a network response is received.
    /// </summary>
    event EventHandler<ResponseEventArgs>? Response;

    /// <summary>
    /// Raised when a frame is added to the page.
    /// </summary>
    /// <remarks>
    /// Raised for every frame, including one that renders in its own process, which is announced
    /// as it is discovered rather than as part of the embedding page's frame tree.
    /// </remarks>
    event EventHandler<IFrame>? FrameAttached;

    /// <summary>
    /// Raised when a frame in the page navigates.
    /// </summary>
    /// <remarks>
    /// This includes a navigation that keeps the frame's document, through the history API or to a
    /// fragment, in which case only the frame's URL has changed.
    /// </remarks>
    event EventHandler<IFrame>? FrameNavigated;

    /// <summary>
    /// Raised when a frame is removed from the page.
    /// </summary>
    event EventHandler<IFrame>? FrameDetached;

    // --- Navigation ---

    /// <summary>
    /// Navigates the page to the specified URL.
    /// </summary>
    /// <param name="url">The URL to navigate to.</param>
    /// <param name="options">Navigation options.</param>
    /// <returns>The response of the navigation, or null.</returns>
    Task<IResponse?> GotoAsync(string url, NavigationOptions? options = null);

    /// <summary>
    /// Navigates back in the page history.
    /// </summary>
    /// <param name="options">Navigation options.</param>
    /// <returns>The response of the navigation, or null.</returns>
    Task<IResponse?> GoBackAsync(NavigationOptions? options = null);

    /// <summary>
    /// Navigates forward in the page history.
    /// </summary>
    /// <param name="options">Navigation options.</param>
    /// <returns>The response of the navigation, or null.</returns>
    Task<IResponse?> GoForwardAsync(NavigationOptions? options = null);

    /// <summary>
    /// Reloads the current page.
    /// </summary>
    /// <param name="options">Navigation options.</param>
    /// <returns>The response of the reload, or null.</returns>
    Task<IResponse?> ReloadAsync(NavigationOptions? options = null);

    // --- Content ---

    /// <summary>
    /// Returns the full HTML content of the page.
    /// </summary>
    /// <returns>The HTML content.</returns>
    Task<string> ContentAsync();

    /// <summary>
    /// Sets the HTML content of the page.
    /// </summary>
    /// <param name="html">The HTML content to set.</param>
    /// <param name="options">Navigation options.</param>
    Task SetContentAsync(string html, NavigationOptions? options = null);

    /// <summary>
    /// Returns the title of the page.
    /// </summary>
    /// <returns>The page title.</returns>
    Task<string> TitleAsync();

    // --- Accessibility ---

    /// <summary>
    /// Fetches the page's accessibility tree. Each returned node carries its role,
    /// accessible name, properties, children, and (where available) a backend DOM
    /// node identifier that <see cref="LocatorByBackendNodeId"/> can target.
    /// </summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A snapshot of the accessibility tree.</returns>
    Task<AccessibilitySnapshot> AccessibilitySnapshotAsync(CancellationToken ct = default);

    /// <summary>
    /// Runs the built-in WCAG accessibility rules against the page's accessibility
    /// tree and returns the violations found. Each violation carries a rule id,
    /// severity, message, and, where the offending element is addressable, the
    /// backend DOM node identifier that <see cref="LocatorByBackendNodeId"/> can target.
    /// </summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The audit result, including the violations and pass count.</returns>
    Task<AccessibilityAuditResult> RunAccessibilityAuditAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns the page's performance metrics: Core Web Vitals (LCP, FCP, CLS, INP)
    /// along with TTFB, JS heap size, and DOM node count. The metrics reflect the most
    /// recent navigation, with the latest Core Web Vitals re-read on each call so values
    /// that settle after load are picked up. Returns null when no metrics have been
    /// collected yet.
    /// </summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The current performance metrics, or null if none have been collected.</returns>
    Task<PerformanceMetrics?> GetPerformanceMetricsAsync(CancellationToken ct = default);

    /// <summary>
    /// Begins recording this page's network traffic as an HTTP archive. Requests and
    /// responses that occur after this call are captured until
    /// <see cref="StopHarRecordingAsync"/> writes them out. Calling this while a
    /// recording is already in progress has no effect.
    /// </summary>
    /// <param name="ct">A token to cancel the operation.</param>
    Task StartHarRecordingAsync(CancellationToken ct = default);

    /// <summary>
    /// Stops the recording started by <see cref="StartHarRecordingAsync"/> and writes
    /// the captured traffic to <paramref name="path"/> as an HTTP archive (HAR 1.2)
    /// file. Throws if no recording is in progress.
    /// </summary>
    /// <param name="path">The file path to write the HAR archive to.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    Task StopHarRecordingAsync(string path, CancellationToken ct = default);

    /// <summary>
    /// Begins recording this page to a video file (MJPEG in an AVI container,
    /// captured via the browser's screencast, which paces frames by screen
    /// updates and shows no pointer cursor). Throws if a recording is already
    /// in progress, including one started by the context's RecordVideo option.
    /// </summary>
    /// <param name="path">The output file path; when null, a file is created under the system temp directory.</param>
    /// <param name="size">The capture resolution; when null, the page's viewport size is used.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The path the video is being written to.</returns>
    Task<string> StartVideoRecordingAsync(string? path = null, ViewportSize? size = null, CancellationToken ct = default);

    /// <summary>
    /// Stops the recording started by <see cref="StartVideoRecordingAsync"/> and
    /// finalizes the video file. Throws if no recording is in progress, or if the
    /// recording was started by the context's RecordVideo option (those span the
    /// page's life and finalize when it closes).
    /// </summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The path of the finalized video file.</returns>
    Task<string> StopVideoRecordingAsync(CancellationToken ct = default);

    // --- Locators ---

    /// <summary>
    /// Creates a locator for the specified selector.
    /// </summary>
    /// <param name="selector">The selector to locate elements.</param>
    /// <param name="options">Locator options.</param>
    /// <returns>A locator for the matching elements.</returns>
    ILocator Locator(string selector, LocatorOptions? options = null);

    /// <summary>
    /// Creates a locator that targets a single element by its backend DOM node
    /// identifier, as reported on <see cref="AccessibilityNode.BackendDOMNodeId"/>
    /// by <see cref="AccessibilitySnapshotAsync"/>. The element is resolved when an
    /// action is first invoked on the locator; if the node is no longer attached to
    /// the document, the action fails.
    /// </summary>
    /// <param name="backendNodeId">The backend DOM node identifier to target.</param>
    /// <returns>A locator for the matching element.</returns>
    ILocator LocatorByBackendNodeId(long backendNodeId);

    /// <summary>
    /// Creates a locator for the elements with the specified ARIA role, and the specified
    /// accessible name when one is given.
    /// </summary>
    /// <param name="role">The ARIA role to match, such as <c>button</c>, <c>link</c> or <c>textbox</c>.</param>
    /// <param name="name">Optional accessible name to filter by. It must equal the computed name exactly.</param>
    /// <returns>A locator for the matching elements.</returns>
    /// <remarks>
    /// Matching runs over the browser's accessibility tree, the same as a <c>role=</c> selector, so
    /// an element's implicit role counts (a <c>&lt;button&gt;</c> is a button, an
    /// <c>&lt;input&gt;</c> a textbox) and the name is the computed accessible name, whether it
    /// comes from text content, a label, <c>aria-labelledby</c> or <c>aria-label</c>. Elements
    /// hidden from the accessibility tree, such as one styled <c>display: none</c> or inside
    /// <c>aria-hidden="true"</c>, do not match. Matching covers the main document only; use <see cref="IFrame.GetByRole"/> to match inside a frame. Reading the accessibility tree needs
    /// a Chromium-based browser.
    /// </remarks>
    ILocator GetByRole(string role, string? name = null);

    /// <summary>
    /// Creates a locator for the elements whose text matches the specified text.
    /// </summary>
    /// <param name="text">The text to match.</param>
    /// <param name="exact">
    /// Whether the text must match the element's whole text, case-sensitively. Omitted or false,
    /// a case-insensitive substring is enough. Either way whitespace is collapsed and trimmed
    /// before comparing.
    /// </param>
    /// <returns>A locator for the matching elements.</returns>
    /// <remarks>
    /// Only the innermost element holding the text matches, not every ancestor that contains it.
    /// An <c>&lt;input&gt;</c> of type <c>button</c>, <c>submit</c> or <c>reset</c> is matched by its
    /// value. Text in the document head, scripts and styles is ignored. Matching covers the main document and its open shadow roots.
    /// </remarks>
    ILocator GetByText(string text, bool? exact = null);

    /// <summary>
    /// Creates a locator for the elements labelled by the specified text.
    /// </summary>
    /// <param name="text">The label text to match.</param>
    /// <param name="exact">
    /// Whether the text must match the whole label, case-sensitively. Omitted or false, a
    /// case-insensitive substring is enough. Either way whitespace is collapsed and trimmed
    /// before comparing.
    /// </param>
    /// <returns>A locator for the matching elements.</returns>
    /// <remarks>
    /// An element's labels are, in order of precedence, the elements its <c>aria-labelledby</c>
    /// names, its <c>aria-label</c>, and the <c>&lt;label&gt;</c> elements associated with a form
    /// control, either through <c>for</c> or by wrapping it. Matching covers the main document and its open shadow roots.
    /// </remarks>
    ILocator GetByLabel(string text, bool? exact = null);

    /// <summary>
    /// Creates a locator for the elements whose <c>placeholder</c> attribute matches the specified text.
    /// </summary>
    /// <param name="text">The placeholder text to match.</param>
    /// <param name="exact">
    /// Whether the text must match the whole attribute value, case-sensitively. Omitted or false, a
    /// case-insensitive substring is enough. Either way whitespace is collapsed and trimmed
    /// before comparing.
    /// </param>
    /// <returns>A locator for the matching elements.</returns>
    ILocator GetByPlaceholder(string text, bool? exact = null);

    /// <summary>
    /// Creates a locator for the element matching the specified test ID.
    /// </summary>
    /// <param name="testId">The test ID to match.</param>
    /// <returns>A locator for the matching elements.</returns>
    ILocator GetByTestId(string testId);

    /// <summary>
    /// Creates a locator for the elements whose <c>title</c> attribute matches the specified text.
    /// </summary>
    /// <param name="text">The title text to match.</param>
    /// <param name="exact">
    /// Whether the text must match the whole attribute value, case-sensitively. Omitted or false, a
    /// case-insensitive substring is enough. Either way whitespace is collapsed and trimmed
    /// before comparing.
    /// </param>
    /// <returns>A locator for the matching elements.</returns>
    ILocator GetByTitle(string text, bool? exact = null);

    /// <summary>
    /// Creates a locator for the elements whose <c>alt</c> attribute matches the specified text.
    /// </summary>
    /// <param name="text">The alt text to match.</param>
    /// <param name="exact">
    /// Whether the text must match the whole attribute value, case-sensitively. Omitted or false, a
    /// case-insensitive substring is enough. Either way whitespace is collapsed and trimmed
    /// before comparing.
    /// </param>
    /// <returns>A locator for the matching elements.</returns>
    ILocator GetByAltText(string text, bool? exact = null);

    // --- Evaluation ---

    /// <summary>
    /// Evaluates a JavaScript expression in the page context.
    /// </summary>
    /// <typeparam name="T">The expected return type.</typeparam>
    /// <param name="expression">The JavaScript expression to evaluate.</param>
    /// <param name="arg">Optional argument to pass to the expression.</param>
    /// <returns>The result of the evaluation.</returns>
    Task<T> EvaluateAsync<T>(string expression, object? arg = null);

    /// <summary>
    /// Evaluates a JavaScript expression and returns a handle to the result.
    /// </summary>
    /// <param name="expression">The JavaScript expression to evaluate.</param>
    /// <param name="arg">Optional argument to pass to the expression.</param>
    /// <returns>A handle to the result.</returns>
    Task<IJSHandle> EvaluateHandleAsync(string expression, object? arg = null);

    // --- Waiting ---

    /// <summary>
    /// Waits for a function to return a truthy value.
    /// </summary>
    /// <typeparam name="T">The expected return type.</typeparam>
    /// <param name="expression">The JavaScript expression to evaluate.</param>
    /// <param name="arg">Optional argument to pass to the expression.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The return value of the function.</returns>
    Task<T> WaitForFunctionAsync<T>(string expression, object? arg = null, double? timeout = null);

    /// <summary>
    /// Waits for the specified load state.
    /// </summary>
    /// <param name="state">The load state to wait for.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    Task WaitForLoadStateAsync(LoadState? state = null, double? timeout = null);

    /// <summary>
    /// Waits until the page's URL matches <paramref name="urlPattern"/>, returning at once when it
    /// already does.
    /// </summary>
    /// <param name="urlPattern">
    /// The URL to wait for. A string containing <c>*</c> is a glob that has to cover the whole URL,
    /// where each <c>*</c> stands for any run of characters, path separators included. Any other
    /// string has to equal the URL exactly. A string without a scheme, such as <c>/dashboard</c>, is
    /// resolved against <see cref="ContextOptions.BaseURL"/> first when one is set.
    /// </param>
    /// <param name="options">The timeout in milliseconds. The other navigation options are unused.</param>
    /// <remarks>
    /// A URL that only starts with or contains the string is not a match:
    /// <c>https://example.com/</c> is not satisfied by <c>https://example.com/account</c>, and
    /// <c>https://example.com/orders?page=1</c> is not satisfied by
    /// <c>https://example.com/orders?page=10</c>. To match part of a URL, use a glob such as
    /// <c>**/orders**</c>, or one of the overloads taking a <see cref="Regex"/> or a predicate.
    /// A navigation that keeps the same document, through the history API or to a fragment,
    /// changes the URL as well and is waited for the same way.
    /// </remarks>
    /// <exception cref="WaitTimeoutException">The URL did not match within the timeout.</exception>
    Task WaitForURLAsync(string urlPattern, NavigationOptions? options = null);

    /// <summary>
    /// Waits until the page's URL matches a regular expression, returning at once when it already
    /// does.
    /// </summary>
    /// <param name="urlPattern">
    /// The expression the URL has to match. It is searched for anywhere in the URL, as
    /// <see cref="Regex.IsMatch(string)"/> does, so anchor it with <c>^</c> and <c>$</c> to match
    /// the whole URL.
    /// </param>
    /// <param name="options">The timeout in milliseconds. The other navigation options are unused.</param>
    /// <remarks>
    /// Navigations that keep the same document, through the history API or to a fragment, are
    /// waited for as well.
    /// </remarks>
    /// <exception cref="WaitTimeoutException">The URL did not match within the timeout.</exception>
    Task WaitForURLAsync(Regex urlPattern, NavigationOptions? options = null);

    /// <summary>
    /// Waits until the page's URL satisfies a predicate, returning at once when it already does.
    /// </summary>
    /// <param name="predicate">
    /// Called with the full URL, and returns <see langword="true"/> for the URL being waited for.
    /// It is called for the current URL and for each URL the page navigates to, from one thread at a
    /// time. An exception it throws ends the wait and propagates to the caller.
    /// </param>
    /// <param name="options">The timeout in milliseconds. The other navigation options are unused.</param>
    /// <remarks>
    /// Navigations that keep the same document, through the history API or to a fragment, are
    /// waited for as well.
    /// </remarks>
    /// <exception cref="WaitTimeoutException">The URL did not match within the timeout.</exception>
    Task WaitForURLAsync(Func<string, bool> predicate, NavigationOptions? options = null);

    /// <summary>
    /// Waits for a network request matching the URL pattern.
    /// </summary>
    /// <param name="urlPattern">The URL pattern to match.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The matching request.</returns>
    Task<IRequest> WaitForRequestAsync(string urlPattern, double? timeout = null);

    /// <summary>
    /// Waits for a network response matching the URL pattern.
    /// </summary>
    /// <param name="urlPattern">The URL pattern to match.</param>
    /// <param name="timeout">Maximum time in milliseconds to wait.</param>
    /// <returns>The matching response.</returns>
    Task<IResponse> WaitForResponseAsync(string urlPattern, double? timeout = null);

    /// <summary>
    /// Waits for a specified amount of time.
    /// </summary>
    /// <param name="timeout">The time to wait in milliseconds.</param>
    Task WaitForTimeoutAsync(double timeout);

    /// <summary>
    /// Waits for a wait condition that a plugin registered with
    /// <see cref="IPluginContext.RegisterWaitCondition"/> to be satisfied on this page.
    /// </summary>
    /// <remarks>
    /// The condition's <see cref="IWaitCondition.EvaluateAsync"/> is called with this page and
    /// <paramref name="options"/> every <see cref="WaitConditionOptions.PollingInterval"/>
    /// milliseconds (default 100) until it returns true. An exception it throws counts as not yet
    /// satisfied, and polling goes on.
    /// </remarks>
    /// <param name="conditionName">The condition's <see cref="IWaitCondition.ConditionName"/>.</param>
    /// <param name="options">Timeout and polling interval. Null waits up to 30 seconds, polling every 100 milliseconds.</param>
    /// <exception cref="ArgumentException">No condition with that name is registered on this page's context.</exception>
    /// <exception cref="WaitTimeoutException">
    /// The condition was not satisfied in time. When the last evaluation threw, that exception is
    /// the inner exception.
    /// </exception>
    /// <exception cref="MotusTargetClosedException">The page was closed before the condition was satisfied.</exception>
    Task WaitForConditionAsync(string conditionName, WaitConditionOptions? options = null);

    // --- Screenshots ---

    /// <summary>
    /// Takes a screenshot of the page.
    /// </summary>
    /// <param name="options">Screenshot options.</param>
    /// <returns>The screenshot as a byte array.</returns>
    Task<byte[]> ScreenshotAsync(ScreenshotOptions? options = null);

    // --- Routing ---

    /// <summary>
    /// Registers a route handler for requests matching the URL pattern.
    /// </summary>
    /// <param name="urlPattern">The URL pattern to match.</param>
    /// <param name="handler">The route handler.</param>
    Task RouteAsync(string urlPattern, Func<IRoute, Task> handler);

    /// <summary>
    /// Removes a previously registered route handler.
    /// </summary>
    /// <param name="urlPattern">The URL pattern to unregister.</param>
    /// <param name="handler">The handler to remove. If null, removes all handlers for the pattern.</param>
    Task UnrouteAsync(string urlPattern, Func<IRoute, Task>? handler = null);

    // --- Misc ---

    /// <summary>
    /// Sets the viewport size.
    /// </summary>
    /// <param name="viewportSize">The new viewport size.</param>
    Task SetViewportSizeAsync(ViewportSize viewportSize);

    /// <summary>
    /// Adds a script tag to the page.
    /// </summary>
    /// <param name="url">URL of the script to add.</param>
    /// <param name="content">Inline script content.</param>
    /// <returns>An element handle to the script element.</returns>
    Task<IElementHandle> AddScriptTagAsync(string? url = null, string? content = null);

    /// <summary>
    /// Adds a style tag to the page.
    /// </summary>
    /// <param name="url">URL of the stylesheet to add.</param>
    /// <param name="content">Inline CSS content.</param>
    /// <returns>An element handle to the style element.</returns>
    Task<IElementHandle> AddStyleTagAsync(string? url = null, string? content = null);

    /// <summary>
    /// Exposes a .NET function to be called from JavaScript.
    /// </summary>
    /// <param name="name">The function name to expose in the page.</param>
    /// <param name="callback">The callback to invoke.</param>
    Task ExposeBindingAsync(string name, Func<object?[], Task<object?>> callback);

    /// <summary>
    /// Closes the page.
    /// </summary>
    /// <param name="runBeforeUnload">Whether to run the beforeunload handler.</param>
    Task CloseAsync(bool? runBeforeUnload = null);

    /// <summary>
    /// Brings the page to the front (activates the tab).
    /// </summary>
    Task BringToFrontAsync();

    /// <summary>
    /// Pauses script execution. Useful for debugging.
    /// </summary>
    Task PauseAsync();

    /// <summary>
    /// Generates a PDF of the page. Only supported in headless Chromium.
    /// </summary>
    /// <param name="path">Optional path to save the PDF to.</param>
    /// <returns>The PDF as a byte array.</returns>
    Task<byte[]> PdfAsync(string? path = null);

    /// <summary>
    /// Emulates the given media type or features.
    /// </summary>
    /// <param name="media">The media type (e.g. "screen", "print").</param>
    /// <param name="colorScheme">The color scheme to emulate.</param>
    Task EmulateMediaAsync(string? media = null, ColorScheme? colorScheme = null);
}
