using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Motus.Abstractions;

namespace Motus.Tests.Browser;

/// <summary>
/// Covers connecting to a browser Motus did not start: seeing what is already open in it, keeping
/// that view accurate, and never ending a browser that belongs to somebody else.
/// </summary>
/// <remarks>
/// The browser under test is started here rather than through Motus, because ownership is the
/// point. A browser handed over by <c>LaunchAsync</c> would be owned, and the distinction these
/// tests exist to pin would not be real.
///
/// It is started on a page of the tests' own and is not handed to a test until that page has
/// loaded. A browser answers on its debugging port before its first tab has gone anywhere, and a
/// tab taken over in that gap is not one that was already in use: it has no address to report
/// until its first navigation lands, and whatever is run in it is discarded when that happens.
/// How long the gap lasts depends on how busy the machine is, so a test that connected inside it
/// passed or failed by the speed of the runner.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class BrowserAttachIntegrationTests
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(10);

    // The page the browser is started on. The title is what shows it has loaded: the browser lists
    // a tab under its address from the moment the navigation is asked for, and under its title
    // only once the document is there. Written with its escapes in place, so that the address the
    // browser reports back is this string whatever it does about the characters underneath.
    private const string StartTitle = "motus-attach-test";
    private const string StartUrl = "data:text/html,%3Ctitle%3E" + StartTitle + "%3C/title%3E";

    private Process? _process;
    private string? _userDataDir;
    private int _port;

    private string HttpEndpoint => $"http://127.0.0.1:{_port}";

    [TestInitialize]
    public async Task Setup()
    {
        string executablePath;
        try
        {
            executablePath = BrowserFinder.Resolve(channel: null, executablePath: null);
        }
        catch (FileNotFoundException)
        {
            Assert.Inconclusive("No browser found on this machine.");
            return;
        }

        _port = AllocateFreePort();
        // Named the way the launcher names its own profiles, so one pattern finds every browser a
        // test run can leave behind rather than every browser but this one.
        _userDataDir = Path.Combine(
            Path.GetTempPath(), "motus-profile-attach-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_userDataDir);

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in ChromiumArgs.Build(new LaunchOptions { Headless = true }, _userDataDir, _port))
            psi.ArgumentList.Add(arg);

        psi.ArgumentList.Add(StartUrl);

        _process = Process.Start(psi);
        Assert.IsNotNull(_process, "The browser process did not start.");

        // Redirected streams nobody reads fill and then block the browser writing to them.
        BrowserOutputDrain.Start(_process.StandardOutput, _process.StandardError);

        await new CdpEndpointPoller().WaitForEndpointAsync(_port, StartupTimeout, CancellationToken.None);
        await WaitForStartPageAsync();
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (_process is not null)
        {
            if (!_process.HasExited)
            {
                try { _process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            }

            _process.Dispose();
            _process = null;
        }

        if (_userDataDir is not null)
        {
            try { Directory.Delete(_userDataDir, recursive: true); } catch { /* best-effort */ }
            _userDataDir = null;
        }
    }

    [TestMethod]
    public async Task ConnectAsync_AdoptsExistingContextsAndPages()
    {
        // The HTTP form is what a caller who chose the port already has, so it is the one used
        // here: this also covers resolving the WebSocket URL from it.
        await using var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        Assert.IsTrue(browser.IsConnected);
        Assert.IsTrue(browser.Contexts.Count > 0, "Connecting adopted no contexts.");

        var page = browser.Contexts.SelectMany(c => c.Pages).FirstOrDefault();
        Assert.IsNotNull(page, "Connecting adopted no pages.");

        // An adopted page is a working page, not just an entry in a list.
        await page.GotoAsync("data:text/html,<h1 id='greeting'>Hello</h1>");

        var text = await page.Locator("#greeting").TextContentAsync();
        Assert.AreEqual("Hello", text);
    }

    [TestMethod]
    public async Task ConnectAsync_AdoptedPageReportsItsUrl()
    {
        await using var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        var page = browser.Contexts.SelectMany(c => c.Pages).FirstOrDefault();
        Assert.IsNotNull(page, "Connecting adopted no pages.");

        // A page taken over mid-life has already navigated, so nothing replays its frame tree.
        // Without seeding it the main frame is missing and this reads as empty.
        Assert.AreEqual(StartUrl, page.Url, "The adopted page did not report the page it was on.");
        Assert.IsNotNull(page.MainFrame);
    }

    [TestMethod]
    public async Task ConnectAsync_WithAdoptionDisabled_HasNoContexts()
    {
        await using var browser = await MotusLauncher.ConnectAsync(
            HttpEndpoint, new ConnectOptions { AdoptExistingTargets = false });

        Assert.IsTrue(browser.IsConnected);
        Assert.AreEqual(0, browser.Contexts.Count);
    }

    [TestMethod]
    public async Task ConnectAsync_DoesNotOwnTheProcess()
    {
        await using var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        Assert.IsFalse(browser.OwnsProcess);
    }

    /// <summary>
    /// A browser Motus attached to belongs to whoever started it. Closing the handle must let go
    /// of it and nothing more.
    /// </summary>
    [TestMethod]
    public async Task CloseAsync_OnAttachedBrowser_LeavesBrowserRunning()
    {
        var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        await browser.CloseAsync();

        Assert.IsFalse(browser.IsConnected);
        Assert.IsFalse(_process!.HasExited, "Closing an attached browser ended a process Motus did not start.");
        Assert.IsTrue(await EndpointAnswersAsync(), "The browser stopped serving its debugging endpoint.");

        // Proof the browser is still usable, not merely still resident.
        await using var reconnected = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());
        Assert.IsTrue(reconnected.IsConnected);
    }

    [TestMethod]
    public async Task DisconnectAsync_LeavesBrowserRunning()
    {
        var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        await browser.DisconnectAsync();

        Assert.IsFalse(browser.IsConnected);
        Assert.IsFalse(_process!.HasExited);
        Assert.IsTrue(await EndpointAnswersAsync());
    }

    /// <summary>
    /// Disconnecting lets go of the contexts locally while leaving them open in the browser.
    /// </summary>
    /// <remarks>
    /// Handles left listed after a disconnect are backed by a transport that is gone, so every
    /// call through them fails obscurely. Letting go of them locally is not the same as closing
    /// them: the tab that was already open has to still be there afterwards, which the reconnect
    /// below is what proves.
    /// </remarks>
    [TestMethod]
    public async Task DisconnectAsync_ReleasesContextsLocallyButLeavesThemOpen()
    {
        var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());
        Assert.IsTrue(browser.Contexts.Count > 0, "Connecting adopted no context to release.");

        await browser.DisconnectAsync();

        Assert.AreEqual(0, browser.Contexts.Count,
            "Contexts are still listed after a disconnect, over a transport that is gone.");

        await using var reconnected = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());
        Assert.IsTrue(reconnected.Contexts.Count > 0,
            "Disconnecting took the browser's contexts with it.");
        Assert.IsTrue(reconnected.Contexts.Any(c => c.Pages.Count > 0),
            "The tab that was open before the disconnect is gone.");
    }

    [TestMethod]
    public async Task DisposeAsync_OnAttachedBrowser_LeavesBrowserRunning()
    {
        var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        await browser.DisposeAsync();

        Assert.IsFalse(_process!.HasExited);
        Assert.IsTrue(await EndpointAnswersAsync());
    }

    [TestMethod]
    public async Task PageOpenedAfterConnect_IsAdopted()
    {
        await using var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        var context = browser.Contexts.First(c => c.Pages.Count > 0);
        var page = context.Pages[0];
        var before = context.Pages.Count;

        // Opened by the page itself, so it is a tab Motus did not create.
        await page.EvaluateAsync<bool>("(() => { window.open('about:blank'); return true; })()");

        var adopted = await WaitForAsync(() => context.Pages.Count > before);
        Assert.IsTrue(adopted, "A page opened while attached never appeared.");
    }

    [TestMethod]
    public async Task PageClosedAfterConnect_IsRetired()
    {
        await using var browser = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());

        var context = browser.Contexts.First(c => c.Pages.Count > 0);
        var opener = context.Pages[0];
        var before = context.Pages.Count;

        await opener.EvaluateAsync<bool>("(() => { window.open('about:blank'); return true; })()");
        Assert.IsTrue(await WaitForAsync(() => context.Pages.Count > before), "The opened page never appeared.");

        var opened = context.Pages.Last();

        // Closed from inside the browser, so the handle is retired by the target going away
        // rather than by Motus having asked for it.
        await opened.EvaluateAsync<bool>("(() => { window.close(); return true; })()");

        var retired = await WaitForAsync(() => !context.Pages.Contains(opened));
        Assert.IsTrue(retired, "A page closed while attached never went away.");
        Assert.IsTrue(opened.IsClosed, "The retired page does not report itself closed.");
    }

    /// <summary>
    /// Declining adoption says what to take over, not what to watch. A tab opened by a page of a
    /// context the caller created is the caller's tab whoever started the browser.
    /// </summary>
    [TestMethod]
    public async Task WithAdoptionDisabled_APopupFromItsOwnContext_IsTracked()
    {
        await using var browser = await MotusLauncher.ConnectAsync(
            HttpEndpoint, new ConnectOptions { AdoptExistingTargets = false });

        var context = await browser.NewContextAsync();
        var opener = await context.NewPageAsync();
        await opener.GotoAsync("data:text/html,<h1>opener</h1>");

        var announced = new TaskCompletionSource<IPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        opener.Popup += (_, popup) => announced.TrySetResult(popup);

        var opened = await opener.EvaluateAsync<string>(
            "window.open('about:blank', '_blank') ? 'opened' : 'blocked'");
        Assert.AreEqual("opened", opened, "The browser refused to open the tab.");

        Assert.IsTrue(await WaitForAsync(() => context.Pages.Count == 2),
            "The tab the page opened never became a page of its context.");

        var completed = await Task.WhenAny(announced.Task, Task.Delay(SettleTimeout));
        Assert.AreSame(announced.Task, completed, "The opener was never told about the tab it opened.");
    }

    /// <summary>
    /// The other half of that promise: a tab belonging to whoever else is using the browser is
    /// still not taken over by a caller who declined adoption.
    /// </summary>
    [TestMethod]
    public async Task WithAdoptionDisabled_ATabOpenedElsewhere_IsNotAdopted()
    {
        await using var declined = await MotusLauncher.ConnectAsync(
            HttpEndpoint, new ConnectOptions { AdoptExistingTargets = false });

        // A second handle stands in for whoever else is using the browser: what it opens lands in
        // a browser context the first handle did not create.
        await using var other = await MotusLauncher.ConnectAsync(HttpEndpoint, new ConnectOptions());
        var elsewhere = other.Contexts.First(c => c.Pages.Count > 0);
        var before = elsewhere.Pages.Count;

        await elsewhere.Pages[0].EvaluateAsync<bool>("(() => { window.open('about:blank'); return true; })()");

        Assert.IsTrue(await WaitForAsync(() => elsewhere.Pages.Count > before),
            "The tab opened elsewhere never appeared, so there is nothing to have declined.");

        // Long enough for an adoption to have landed if one were coming.
        await Task.Delay(1000);

        Assert.AreEqual(0, declined.Contexts.Count,
            "A tab Motus did not open was taken over by a handle that declined adoption.");
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + SettleTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;

            await Task.Delay(50);
        }

        return condition();
    }

    /// <summary>
    /// Waits until the browser lists its first tab under the start page's title, which is when
    /// that page has loaded and the tab has stopped moving.
    /// </summary>
    private async Task WaitForStartPageAsync()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var deadline = DateTime.UtcNow + StartupTimeout;
        var listed = "nothing";

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                listed = await client.GetStringAsync($"{HttpEndpoint}/json/list");

                using var targets = JsonDocument.Parse(listed);
                foreach (var target in targets.RootElement.EnumerateArray())
                {
                    if (target.TryGetProperty("type", out var type) && type.GetString() == "page"
                        && target.TryGetProperty("title", out var title) && title.GetString() == StartTitle)
                    {
                        return;
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // Not answering yet, or cut off mid-answer. Asked again below.
            }

            await Task.Delay(50);
        }

        Assert.Fail(
            $"The browser never finished loading the page it was started on within {StartupTimeout.TotalSeconds}s. "
            + $"It last listed: {listed}");
    }

    private async Task<bool> EndpointAnswersAsync()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            var json = await client.GetStringAsync($"{HttpEndpoint}/json/version");
            return json.Contains("webSocketDebuggerUrl", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static int AllocateFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
