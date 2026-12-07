# Getting Started

Motus is a browser automation and testing framework for .NET that communicates directly with browsers over CDP and WebDriver BiDi, with no Node.js sidecar required. This guide walks through installation, writing your first test, and running it.

## Prerequisites

- .NET 10 SDK or later
- A test framework of your choice (MSTest, NUnit, or xUnit)

## Installation

Add the Motus core package and the integration for your test framework:

```bash
# Core package (always required)
dotnet add package Motus

# Pick one test framework integration
dotnet add package Motus.Testing.MSTest.v4   # MSTest 4, which `dotnet new mstest` uses
dotnet add package Motus.Testing.MSTest      # MSTest 3
dotnet add package Motus.Testing.NUnit
dotnet add package Motus.Testing.xUnit
```

Install the CLI tool and download a browser:

```bash
dotnet tool install --global Motus.Cli
motus install
```

`motus install` downloads Chromium by default. Firefox is downloaded on Windows only; on macOS and Linux the command prints how to install it with the system package manager:

```bash
motus install --channel firefox
```

Chrome and Edge are not downloaded. To test against them, install them on the machine the usual way and set `launch.channel` to `Chrome` or `Edge` (see [Configuration](guides/configuration.md)).

Optionally, add the Roslyn analyzers to catch common mistakes at compile time:

```bash
dotnet add package Motus.Analyzers
```

## Your First Test

### MSTest

MSTest uses a shared browser across the assembly with one isolated context per test. The browser launches when the first test needs it and closes when the run ends, so a test class is all you need:

```csharp
// SearchTests.cs
using Motus.Testing.MSTest;
using static Motus.Assertions.Expect;

[TestClass]
public class SearchTests : MotusTestBase
{
    [TestMethod]
    public async Task PageHasTitle()
    {
        await Page.GotoAsync("https://example.com");

        await That(Page).ToHaveTitleAsync("Example Domain");
    }

    [TestMethod]
    public async Task ClickLink()
    {
        await Page.GotoAsync("https://example.com");

        await Page.GetByRole("link", "More information...").ClickAsync();

        await That(Page).ToHaveUrlAsync("*iana.org*");
    }
}
```

Launch settings such as headed mode or a browser channel go in `motus.config.json`. For options that have to be set in code, see [Browser lifecycle](guides/testing-frameworks.md#browser-lifecycle).

### NUnit

NUnit launches a browser per fixture and creates one context per test. No assembly-level setup is needed.

```csharp
using Motus.Testing.NUnit;
using static Motus.Assertions.Expect;

[TestFixture]
public class SearchTests : MotusTestBase
{
    [Test]
    public async Task PageHasTitle()
    {
        await Page.GotoAsync("https://example.com");

        await That(Page).ToHaveTitleAsync("Example Domain");
    }
}
```

### xUnit

xUnit uses a class fixture: each test class gets its own context and page, and the shared browser launches when the first class needs it. There is nothing else to declare.

```csharp
using Motus.Testing.xUnit;
using static Motus.Assertions.Expect;

public class SearchTests : IClassFixture<BrowserContextFixture>
{
    private readonly BrowserContextFixture _fixture;

    public SearchTests(BrowserContextFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task PageHasTitle()
    {
        await _fixture.Page.GotoAsync("https://example.com");

        await That(_fixture.Page).ToHaveTitleAsync("Example Domain");
    }
}
```

## Running Tests

Run tests with the standard `dotnet test` command:

```bash
dotnet test
```

Or use the Motus CLI for richer output and reporting:

```bash
motus run bin/Release/net10.0/MyTests.dll --reporter console
```

Add `--visual` to open the Blazor-based visual runner:

```bash
motus run bin/Release/net10.0/MyTests.dll --visual
```

### Headed Mode

By default Motus runs headless. To see the browser while developing tests, set `Headless = false` in your launch options or use an environment variable:

```bash
MOTUS_HEADLESS=false dotnet test
```

### Slow Motion

Slow down every operation to watch what the test is doing:

```bash
MOTUS_SLOWMO=500 dotnet test
```

## Core Concepts

### Locators

Locators are the primary way to find elements on a page. They auto-wait for elements to be actionable before performing operations.

```csharp
// CSS selector
Page.Locator("button.submit")

// Semantic selectors (preferred)
Page.GetByRole("button", "Submit")
Page.GetByText("Welcome")
Page.GetByLabel("Email address")
Page.GetByPlaceholder("Search...")
Page.GetByTestId("login-form")
```

`GetByRole` matches implicit roles and computed accessible names, so a plain `<button>Submit</button>` is found without a `role` or `aria-label` attribute, and the name must match exactly. `GetByLabel` finds a control through its `<label for>`, a wrapping `<label>`, `aria-labelledby` or `aria-label`. `GetByText`, `GetByLabel`, `GetByPlaceholder`, `GetByTitle` and `GetByAltText` match a case-insensitive substring by default; pass `exact: true` to require the whole text, case-sensitively. `GetByRole` reads the browser's accessibility tree, which only Chromium-based browsers expose, so on Firefox it throws a `NotSupportedException` and `GetByLabel`, `GetByText` or `GetByTestId` is the one to use; every other locator works on both:

```csharp
Page.GetByText("welcome")               // matches "Welcome back, Ada"
Page.GetByText("Welcome", exact: true)  // matches only "Welcome"
```

Locators can be chained and filtered:

```csharp
Page.GetByRole("listitem")
    .Filter(new LocatorOptions { HasText = "Product A" })
    .Locator("button.add-to-cart")
    .ClickAsync();
```

A filter or an index applies where it is written in the chain, to the elements matched up to that point:

```csharp
Page.Locator(".row").Nth(1).Locator("td")   // every cell of the second row
Page.Locator(".row").Locator("td").Nth(1)   // the second cell, counting across every row
```

### Actions

Common interactions on locators:

```csharp
await locator.ClickAsync();
await locator.FillAsync("hello@example.com");
await locator.SelectOptionAsync("medium");
await locator.CheckAsync();
await locator.PressAsync("Enter");
```

Clicking, double-clicking, hovering, tapping, checking, and unchecking all act on the center of the element, so each one first scrolls the element into view: the page, any scrollable container it sits in, and the frames around it. An element that is already in view is left where it is. The scroll is repeated while the action waits, so an element that layout pushes back out of view is brought back before the pointer moves.

`CheckAsync` and `UncheckAsync` click only when the element is not already in the state asked for, and read the state back afterwards. A click that changes nothing, because a handler cancelled it or the page reset the box, throws a `MotusException` that says so rather than returning as though it had worked. They act on checkboxes, radio buttons, elements with a checkable ARIA role (`checkbox`, `switch`, `radio`, and the menu item variants) read through `aria-checked`, and a `<label>` for one of those. Anything else throws, and so does unchecking a radio button, which only checking another in its group can do.

A click can name a mouse button or hold modifier keys by passing `MouseButtonOptions`. It runs the same actionability checks as a plain click, so the element is scrolled into view and still has to be visible, enabled, settled, and receiving events before the button goes down. Assembling the same click from a bounding box and `Page.Mouse` skips every one of those checks, which is why a right-click or a modified click belongs on the locator. Double-clicking stays left-button only.

```csharp
// Right-click, then pick from the menu the page draws for itself
await Page.Locator("tr.report").ClickAsync(new MouseButtonOptions(MouseButton.Right));
await Page.GetByRole("menuitem", "Export as CSV").ClickAsync();

// Middle-click, and a click with Control held
await link.ClickAsync(new MouseButtonOptions(MouseButton.Middle));
await link.ClickAsync(new MouseButtonOptions(Modifiers: KeyModifier.Control));

// Modifiers combine
await cell.ClickAsync(new MouseButtonOptions(Modifiers: KeyModifier.Control | KeyModifier.Shift));
```

![A right-click on a table row, with the page's own context menu open over it offering Open, Duplicate, Export as CSV and Delete](images/getting-started-context-menu.png)

The menu above is the page's own, drawn in HTML because the page handled the `contextmenu` event itself. That is the kind of menu a test can read and click. A browser's native context menu is drawn outside the page, so it neither appears in a screenshot nor answers to a locator.

#### Keyboard input

`locator.PressAsync` focuses the element and presses a key on it. The element has to be visible and enabled but not editable, so pressing Enter or Space on a button activates it the way a user's key press would. `Page.Keyboard` presses keys on whatever has focus.

```csharp
await Page.GetByRole("button", "Cancel").PressAsync("Enter");   // clicks the button
await Page.GetByLabel("Search").PressAsync("Enter");            // submits the form
await Page.Keyboard.PressAsync("Control+a");                   // a shortcut, types nothing
await Page.Keyboard.PressAsync("Shift+Tab");
```

Keys follow a US keyboard layout. Name a key by the value it produces (`"a"`, `"A"`, `"!"`, `"Enter"`, `"Escape"`, `"ArrowDown"`, `"F5"`) or by the physical key's code (`"KeyA"`, `"Digit1"`, `"ShiftRight"`, `"ControlRight"`, `"NumpadEnter"`, `"Numpad0"`). `"Space"` also names the space bar. Join keys with `+` to press them together; a `+` that does not follow a key name is the plus key, so `"+"` and `"Shift++"` both press it. A name that is not a key throws an `ArgumentException` such as `Unknown key: 'Esc'` before anything is pressed.

Held modifiers apply to the keys pressed under them. With Shift held, `"a"` arrives as `"A"`. With Control, Alt or Meta held, a key produces no text, so `"Control+a"` reaches the page as a shortcut and leaves the field's value alone.

`TypeAsync` presses one key per character. `"\n"` and `"\r"` press Enter, which starts a new line in a text area and submits the form from a single-line field. A character with no key on a US layout, such as `é`, an emoji, or `"\t"`, is inserted as text without key events, the way `Keyboard.InsertTextAsync` does. To move focus to the next field, press Tab with `PressAsync("Tab")` rather than typing `"\t"`.

On Firefox, keys travel as WebDriver BiDi key actions and every key above works the same way, with two differences. WebDriver has no value for CapsLock, NumLock, ScrollLock, PrintScreen, ContextMenu or the media and volume keys, so pressing one of them on Firefox throws a `NotSupportedException` that names the key. And since WebDriver BiDi cannot insert text, `TypeAsync` presses a character off the US layout as a key of its own rather than inserting it.

#### Per-call timeouts

Most actions take a timeout in milliseconds as their last argument, which overrides the default for that one call:

```csharp
await locator.ClickAsync(timeout: 2000);
await locator.ClickAsync(new MouseButtonOptions(MouseButton.Right), timeout: 2000);
```

Typing and pressing carry theirs in their options record, alongside the key delay:

```csharp
await locator.TypeAsync("hello", new KeyboardTypeOptions(Delay: 50, Timeout: 2000));
await locator.PressAsync("Enter", new KeyboardPressOptions(Timeout: 2000));
```

Selecting an option takes one through an overload that accepts the values as an array. The timeout there has no default, so passing values on their own still means what it always did:

```csharp
await locator.SelectOptionAsync(["large"], timeout: 2000);
```

### Assertions

Assertions re-evaluate until they pass or a timeout is reached, so there is no need to wait for a value the page has not settled on yet, or for an element that has still to render: `ToBeVisibleAsync` or `ToHaveTextAsync` straight after a click waits for the element to appear. An assertion that absence answers treats a locator that matches nothing as a result, so `ToBeHiddenAsync` and `Not.ToBeVisibleAsync` pass at once when the element is not there. Use `Expect.That()` or import it statically:

```csharp
using static Motus.Assertions.Expect;

// Page assertions
await That(Page).ToHaveTitleAsync("Dashboard");
await That(Page).ToHaveUrlAsync("**/dashboard");

// Locator assertions
await That(Page.GetByRole("heading")).ToHaveTextAsync("Welcome");
await That(Page.GetByRole("button", "Submit")).ToBeEnabledAsync();

// Negation
await That(Page.Locator(".spinner")).Not.ToBeVisibleAsync();
```

### Navigation

```csharp
await Page.GotoAsync("https://example.com");
await Page.GoBackAsync();
await Page.GoForwardAsync();
await Page.ReloadAsync();

// Wait for a specific URL after an action triggers navigation
await Page.WaitForURLAsync("**/dashboard");
```

`WaitForURLAsync` returns at once when the URL already matches. A string with no `*` has to be the whole URL, so `WaitForURLAsync("https://example.com/")` waits for the site's root and is not satisfied by `https://example.com/account`. The browser's normal form counts as the same URL, so `https://example.com` without the trailing slash also matches the root. When the context has a `BaseURL`, a string without a scheme is resolved against it first, as `GotoAsync` does, so `WaitForURLAsync("/dashboard")` waits for that page under the base URL. A string containing `*` is a glob that has to cover the whole URL, where each `*` stands for any run of characters, path separators included. For anything a glob cannot say, pass a `Regex` or a predicate instead:

```csharp
await Page.WaitForURLAsync(new Regex(@"/orders/\d+$"));
await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/checkout");
```

The wait sees navigations that keep the same document as well, such as a single-page application changing its route through `history.pushState`. `IFrame.WaitForURLAsync` takes the same arguments and waits on that frame's own URL.

`ToHaveUrlAsync` matches a string the same way, so a wait and an assertion given the same string agree.

A tab the page opens for itself, through `window.open` or a link with `target="_blank"`, is a page like any other: it joins the context's pages and the page that opened it raises `Popup` with the new `IPage`. Subscribe before the click that opens it, since the tab can arrive before the click returns. The new tab is often still on `about:blank` when it is handed over, so wait on it rather than reading its URL straight away.

```csharp
var opened = new TaskCompletionSource<IPage>(TaskCreationOptions.RunContinuationsAsynchronously);
Page.Popup += (_, popup) => opened.TrySetResult(popup);

await Page.GetByRole("link", "Open report").ClickAsync();

IPage report = await opened.Task;
await report.WaitForLoadStateAsync();
```

See [Browser Lifecycle](architecture/browser-lifecycle.md#popups-and-new-tabs) for how those tabs are tracked.

## Configuration

Motus supports a layered configuration model: `motus.config.json` < environment variables < code. Create a `motus.config.json` in your project root for shared defaults:

```json
{
  "launch": {
    "headless": true,
    "channel": "chromium",
    "timeout": 30000
  },
  "assertions": {
    "timeout": 5000
  },
  "failure": {
    "screenshot": true,
    "screenshotPath": "test-results/screenshots"
  }
}
```

Environment variables use the `MOTUS_` prefix and override JSON values. Code-supplied `LaunchOptions` and `ContextOptions` take the highest precedence.

See [Configuration](guides/configuration.md) for the full schema reference.

## What's Next

- [Configuration](guides/configuration.md) -- full config schema and environment variables
- [Testing Frameworks](guides/testing-frameworks.md) -- deeper framework integration details
- [Network Interception](guides/network-interception.md) -- mock API responses and intercept requests
- [Accessibility Testing](guides/accessibility-testing.md) -- built-in WCAG 2.1 auditing
- [Recording and Code Generation](guides/recording-and-codegen.md) -- record browser sessions into test code
- [MCP Server](guides/mcp-server.md) -- drive a browser from AI agents over the Model Context Protocol
- [Plugin Extensibility](extensions/getting-started.md) -- build custom selectors, hooks, and reporters
- [Architecture Overview](architecture/overview.md) -- how Motus works under the hood
