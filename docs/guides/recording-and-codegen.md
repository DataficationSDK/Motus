# Recording and Code Generation

Motus ships two CLI commands that eliminate the need to write browser test boilerplate by hand. `motus record` watches your interactions with a live browser and emits a ready-to-compile C# test file. `motus codegen` inspects one or more pages and generates strongly-typed Page Object Model (POM) classes. Both commands are part of `Motus.Cli`.

---

## motus record

`motus record` opens a headed browser, injects a lightweight recorder script into every page frame, and converts your clicks, keystrokes, and navigation into C# test code. When you press **Enter** in the terminal the recording stops, actions are coalesced, and the output file is written.

### How it works

1. **Browser launch.** A headed browser instance is launched (or an existing one is attached to via `--connect`). A new page is opened at the configured viewport size (default 1024x768, adjustable with `--width` and `--height`).
2. **Script injection.** The `ActionCaptureEngine` registers a DOM binding and injects the recorder script via `AddInitScript` so that the listener survives page navigations automatically. The script is also evaluated immediately on the current page if one is already loaded.
3. **Event capture.** The `InputStateMachine` receives raw DOM events (mouse, keyboard, form changes) through the binding callback and the CDP session. Navigations of the main frame are captured from the page's main-frame navigation event; navigations inside an iframe are not recorded. Dialog open/close state is tracked across the `Dialog` page event and the `Page.javascriptDialogClosed` CDP event. File chooser activations are captured via the `FileChooser` page event.
4. **Selector inference.** For actions that target a specific element (click, fill, select, check, file upload), the `SelectorInferenceEngine` resolves the element and walks registered selector strategies in priority order until it finds a selector that matches exactly one node in the DOM.
5. **Code emission.** After `StopAsync` drains the inference pipeline, `CodeEmitter` coalesces consecutive fill actions on the same selector (to handle CDP latency) and emits one line of C# per action using the chosen framework template.

### CLI options

| Option | Default | Description |
|---|---|---|
| `--url` | _(none)_ | Starting URL to navigate to. Recording has already started when the page navigates, so the navigation is recorded as a `GotoAsync` step |
| `--output` | `recorded-test.cs` | Output file path for the generated test code |
| `--framework` | `mstest` | Test framework (`mstest`, `xunit`, `nunit`) |
| `--connect` | _(none)_ | Debugging endpoint of an existing browser: the HTTP endpoint it was started with (e.g. `http://localhost:9222`), or its full browser WebSocket URL (`ws://localhost:9222/devtools/browser/<id>`) |
| `--selector-priority` | _(none)_ | Comma-separated strategy order, e.g. `data-testid,role,text,css`. A name that matches no strategy stops the recording before it starts. |
| `--class-name` | `RecordedTest` | Name of the generated test class |
| `--method-name` | `RecordedScenario` | Name of the generated test method |
| `--namespace` | `Motus.Generated` | Namespace for the generated file |
| `--preserve-timing` | `false` | Emit `Task.Delay` calls between actions matching the original timing gaps (gaps shorter than 250 ms are omitted) |
| `--width` | `1024` | Viewport width in pixels |
| `--height` | `768` | Viewport height in pixels |

Without `--output`, `--framework` or `--selector-priority`, the values come from the `recorder` section of `motus.config.json`: `recorder.output` names the directory `recorded-test.cs` is written to. An unknown framework, from either place, stops the command before the browser opens.

When `--connect` is not provided, the command always launches a headed browser regardless of any other flags. There is no `--headless` option for `motus record`.

### Basic example

```bash
motus record --url https://example.com/login --output tests/LoginTest.cs --framework xunit --class-name LoginTest --method-name CanSignIn
```

When you press **Enter**, the command writes the test to `tests/LoginTest.cs` and a selector manifest next to it, `tests/LoginTest.selectors.json`. The manifest records each emitted selector with its source file and line, the page URL it was recorded on, and a fingerprint of the element when one could be taken, and is what [`motus check-selectors`](../reference/cli.md#motus-check-selectors) reads with `--manifest`.

---

## Action capture

The following action types are captured during a recording session:

| Action | Trigger | Emitted as |
|---|---|---|
| **Click** | `mousedown` followed by `mouseup` within 300 ms and 10 px | `page.Locator(selector).ClickAsync()` |
| **Fill** | `input` DOM events; consecutive input on a field becomes one fill with the value the field ended with | `page.Locator(selector).FillAsync(value)` |
| **Select** | `change` on `<select>` elements | `page.Locator(selector).SelectOptionAsync(value)` |
| **Check / Uncheck** | `change` on checkboxes and radio buttons | `page.Locator(selector).CheckAsync()` or `UncheckAsync()` |
| **Navigate** | Main-frame navigation | `page.GotoAsync(url)` |
| **Dialog** | `Dialog` page event + `Page.javascriptDialogClosed` CDP event | `page.Dialog += (_, d) => d.AcceptAsync()` or `d.DismissAsync()` |
| **File upload** | `FileChooser` page event | `page.Locator(selector).SetInputFilesAsync(...)` |
| **Scroll** | `wheel` DOM event | `page.Mouse.MoveAsync(x, y)` + `page.Mouse.WheelAsync(dx, dy)` |
| **Keyboard** | `keydown` of a key that does not type a character, such as Enter, Tab, Escape or an arrow key | `page.Keyboard.PressAsync(key)` |

When selector inference fails for an action that requires a selector, the emitter writes a `// TODO:` comment with the coordinates and value so you can supply the selector manually.

---

## Selector inference

The `SelectorInferenceEngine` determines the best unique selector for each captured element. The process runs as an async pipeline that drains between the raw event channel and the resolved action channel.

### Resolution order

1. If the recorder script stored a reference to the target element at event time (via `__motus_get_target__`), that handle is retrieved directly. This survives DOM mutations that occur between the event and inference.
2. If no stored reference is available, the element is located by coordinate hit-testing using `DOM.getNodeForLocation` over CDP.

### Strategy priority

Once the element handle is obtained, each registered `ISelectorStrategy` is tried in priority order. The first strategy that produces a selector satisfying both of these conditions is accepted:

- The selector is no longer than the configured maximum length (default 200 characters).
- Resolving the selector against the page's main frame (with shadow DOM piercing) returns exactly one match.

If no strategy produces a unique selector within the configured inference timeout, the selector is recorded as `null` and a `// TODO:` comment is emitted in the output file.

### The element as it was when you acted

Inference runs after the page has handled the action, and a page often changes the element it handles: a "Show more" toggle reads "Show less", a "Like" becomes "Liked", a button gains an `active` class. A recorded test replays from the page as it was before the action, so a selector built from the changed element would find nothing.

The built-in strategies (test id, role, text, CSS and XPath) therefore also build their selectors inside the recorder's event listener, which runs in the capture phase ahead of the page's handlers: at `pointerdown` for a click, at `click` for a checkbox or radio, at the first `input` of a fill, and at `change` for a select. When a strategy's selector from the event differs from the one it builds at inference, the one from the event is recorded, on two conditions checked against the page as it is now:

- The strategy's selector for the element as it is now finds exactly that element, as every recorded selector must.
- The selector from the event finds no element other than the target. It may find nothing at all, since the target no longer reads that way; any other element it finds is taken to be there on replay too.

A selector can also differ while the element reads exactly as it did, because some strategies choose a form by looking at the rest of the page. The text strategy writes `text=Upload` while no other element holds "upload", and the quoted `text="Upload"` once a status line reading "Uploading..." appears. The CSS strategy writes a step as its bare tag while no sibling shares the tag, and with `:nth-of-type(1)` once one does. The selector from the event can then find the element the action added and fail the second condition. When it does, and the two selectors differ only in that form, the current selector is checked like any other: it is recorded if it finds exactly the target.

In every other case where either condition fails, the strategy is skipped and the next one is tried. Strategies registered by a plugin build their selectors in .NET rather than in the page, so they still read the element as it is at inference.

The default strategy order can be overridden with `--selector-priority`, with `recorder.selectorPriority` in `motus.config.json`, or in code with `SelectorInferenceOptions.SelectorPriority` for a recording and `PageAnalysisOptions.SelectorPriority` for code generation.

---

## motus codegen

`motus codegen` analyzes one or more live web pages and generates a `.g.cs` partial class for each page. Each class includes typed `ILocator` properties for discovered elements, a constructor, a `NavigateAsync` method, and auto-generated form action helpers for forms that contain a submit button.

### How it works

1. A browser is launched (or connected to) based on the provided options.
2. For each URL the page is loaded and `WaitForLoadStateAsync(NetworkIdle)` is called before analysis begins.
3. `PageAnalysisEngine` crawls the DOM, discovers interactive elements, and runs selector inference on each one.
4. `PomEmitter` converts the list of `DiscoveredElement` records into a partial C# class and writes it to `<ClassName>.g.cs` in the output directory, together with a selector manifest, `<ClassName>.selectors.json`, that [`motus check-selectors`](../reference/cli.md#motus-check-selectors) reads with `--manifest`.
5. Class names are derived from the page URL by `PageClassNameDeriver`: the host's segments (without `www`) and then the path's segments, each in PascalCase, followed by `Page`. `https://example.com/login` becomes `ExampleComLoginPage`.

### CLI options

| Option | Default | Description |
|---|---|---|
| `url` (argument) | _(none)_ | One or more URLs to analyze (zero or more; optional with `--connect` or `--headed`) |
| `--output` | `.` | Output directory for generated files |
| `--namespace` | `Motus.Generated` | Namespace for generated classes |
| `--selector-priority` | _(none)_ | Comma-separated strategy order by strategy name, e.g. `data-testid,role,text,css`. The built-in names are `data-testid`, `role`, `text`, `css` and `xpath`; strategies left out keep their default order after the ones named |
| `--timeout` | `30000` | Navigation timeout in milliseconds |
| `--detect-listeners` | `false` | Run a second analysis pass using `DOMDebugger.getEventListeners` to discover elements with directly-attached JS handlers (vanilla JS, jQuery). React event delegation is not captured. |
| `--connect` | _(none)_ | Debugging endpoint of an existing browser: the HTTP endpoint it was started with (e.g. `http://localhost:9222`), or its full browser WebSocket URL (`ws://localhost:9222/devtools/browser/<id>`). When provided and no URLs are given, a page already open in that browser is analyzed. |
| `--headed` | `false` | Launch a visible browser so you can navigate interactively. The CLI prompts you to press Enter when you are ready for analysis. |
| `--scope` | _(none)_ | CSS selector to limit element discovery to a container, e.g. `"#login-form"` or `".modal-dialog"` |

At least one of: a URL argument, `--connect`, or `--headed` must be provided.

Without `--selector-priority`, the order comes from `recorder.selectorPriority` in `motus.config.json`. A name that matches no strategy stops the command with an error.

When `--headed` is used without URLs, the CLI opens a blank page and waits for you to navigate before prompting for analysis. When `--headed` is combined with URLs, it navigates to each URL and pauses for interaction before analyzing.

When `--connect` is used without URLs, the engine analyzes the last page listed in the first browser context that has any pages open.

### Generated output

Each generated file is a partial class that you extend with your own assertion and helper methods:

```csharp
// <auto-generated/>
using Motus.Abstractions;

namespace Motus.Generated;

public partial class ExampleComLoginPage
{
    private readonly IPage _page;

    public ExampleComLoginPage(IPage page) => _page = page;

    public Task NavigateAsync() => _page.GotoAsync("https://example.com/login");

    // Locators
    public ILocator UsernameInput => _page.Locator("#username");
    public ILocator PasswordInput => _page.Locator("#password");
    public ILocator SignInButton => _page.Locator("data-testid=sign-in");

    // Form actions
    public async Task SubmitSignInFormAsync(string username, string password)
    {
        await UsernameInput.FillAsync(username);
        await PasswordInput.FillAsync(password);
        await SignInButton.ClickAsync();
    }
}
```

Elements for which no unique selector could be inferred are emitted as `// TODO:` comments so you can fill them in manually.

---

## Framework output options

`motus record` supports three test frameworks via `--framework`. The generated boilerplate differs per framework but the body of the test method is identical.

### MSTest (default)

```csharp
using Motus.Abstractions;
using Motus.Testing.MSTest;

namespace Motus.Generated;

[TestClass]
public class RecordedTest : MotusTestBase
{
    [TestMethod]
    public async Task RecordedScenario()
    {
        var page = Page;

        // recorded actions...
    }
}
```

### xUnit

```csharp
using Motus.Abstractions;
using Motus.Testing.xUnit;

namespace Motus.Generated;

public class RecordedTest : IClassFixture<BrowserContextFixture>
{
    private readonly BrowserContextFixture _fixture;

    public RecordedTest(BrowserContextFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task RecordedScenario()
    {
        var page = _fixture.Page;

        // recorded actions...
    }
}
```

The class declares its own fixture, so it runs with nothing else added to the test project. A class generated by an earlier release carries `[Collection(nameof(MotusCollection))]` without `IClassFixture<BrowserContextFixture>`; add the interface to the class declaration, or record it again, for it to run.

### NUnit

```csharp
using Motus.Abstractions;
using Motus.Testing.NUnit;

namespace Motus.Generated;

[TestFixture]
public class RecordedTest : MotusTestBase
{
    [Test]
    public async Task RecordedScenario()
    {
        var page = Page;

        // recorded actions...
    }
}
```

---

## Practical workflow

The typical workflow when building a new test suite from scratch:

**Step 1 - Generate page objects for your application.**

```bash
motus codegen https://myapp.local/login https://myapp.local/dashboard \
    --output tests/Pages \
    --namespace MyApp.Tests.Pages \
    --selector-priority data-testid,role,css
```

This writes `MyappLocalLoginPage.g.cs` and `MyappLocalDashboardPage.g.cs` to `tests/Pages/`, each with its selector manifest (`MyappLocalLoginPage.selectors.json` and `MyappLocalDashboardPage.selectors.json`).

**Step 2 - Record a scenario.**

```bash
motus record --url https://myapp.local/login \
    --output tests/LoginFlow.cs \
    --framework xunit \
    --namespace MyApp.Tests \
    --class-name LoginFlowTests \
    --method-name CanLoginAndReachDashboard
```

Interact with the browser. When done, press **Enter**. The recorded steps are written to `tests/LoginFlow.cs`, and their selector manifest to `tests/LoginFlow.selectors.json`.

**Step 3 - Refactor the recorded test to use your page objects.**

Replace the raw `page.Locator(...)` calls in the generated test body with calls to the typed page object methods you generated in step 1:

```csharp
var loginPage = new MyappLocalLoginPage(page);
await loginPage.NavigateAsync();
await loginPage.SubmitSignInFormAsync("alice@example.com", "hunter2");
```

**Step 4 - Connect to a running application for iterative codegen.**

```bash
# Start Chrome with remote debugging enabled
google-chrome --remote-debugging-port=9222

# Analyze whatever page is currently open
motus codegen --connect http://localhost:9222 --output tests/Pages --namespace MyApp.Tests.Pages
```

---

## See also

- [Configuration](configuration.md) - browser launch options and timeouts
- [Testing Frameworks](testing-frameworks.md) - `MotusTestBase`, fixtures, and collection setup
- [Network Interception](network-interception.md) - intercept and mock requests during recorded playback
