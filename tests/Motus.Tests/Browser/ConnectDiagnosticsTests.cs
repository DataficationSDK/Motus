using Motus.Abstractions;

namespace Motus.Tests.Browser;

/// <summary>
/// What a connection that runs out of time says about itself.
/// </summary>
/// <remarks>
/// Connecting is three waits one after another, and a single message covering all three leaves a
/// caller unable to tell a browser that never opened its debugging port from one that opened it
/// and then stopped answering. These pin that each wait names itself.
/// </remarks>
[TestClass]
public class ConnectDiagnosticsTests
{
    /// <summary>
    /// Nothing listens on port 1, so every attempt is refused. How quickly is the operating
    /// system's call: Windows takes about a second over a refused loopback connection, so a wait
    /// with a shorter budget can run out before its first attempt has finished failing.
    /// </summary>
    private const string DeadEndpoint = "http://127.0.0.1:1";

    private static readonly TimeSpan PollBudget = TimeSpan.FromMilliseconds(400);

    [TestMethod]
    public async Task WaitForEndpoint_SaysWhyTheLastAttemptFailed()
    {
        var poller = new CdpEndpointPoller();

        var ex = await Assert.ThrowsExceptionAsync<MotusTimeoutException>(async () =>
            await poller.WaitForEndpointAsync(new Uri(DeadEndpoint), PollBudget, CancellationToken.None));

        Assert.IsNotNull(poller.LastAttemptError, "the poller kept nothing about why the attempts failed");
        StringAssert.Contains(ex.Message, "The last attempt to reach it said");
        StringAssert.Contains(ex.Message, poller.LastAttemptError.Message);
    }

    [TestMethod]
    public async Task Connect_WhenTheEndpointNeverOffersAWebSocketUrl_SaysWhatItAnsweredInstead()
    {
        // Something is listening, so every attempt completes on every platform, and it is not a
        // browser, so none of them produces a WebSocket URL. The dead endpoint above would exercise
        // the same wait, but whether one of its attempts has failed by the time the budget runs out
        // depends on the platform, and the message can only name a failure it has seen.
        using var endpoint = new StallingCdpEndpoint(completeHandshake: false, offersWebSocketUrl: false);

        var ex = await Assert.ThrowsExceptionAsync<MotusTimeoutException>(async () =>
            await MotusLauncher.ConnectAsync(endpoint.HttpEndpoint, new ConnectOptions { Timeout = 1500 }));

        StringAssert.Contains(ex.Message, "never answered with a WebSocket URL");
        StringAssert.Contains(ex.Message, "The last attempt to reach it said");
        StringAssert.Contains(ex.Message, "answered without a webSocketDebuggerUrl");
    }

    [TestMethod]
    public async Task Connect_WhenTheWebSocketNeverOpens_NamesTheWebSocket()
    {
        using var endpoint = new StallingCdpEndpoint(completeHandshake: false);

        var ex = await Assert.ThrowsExceptionAsync<MotusTimeoutException>(async () =>
            await MotusLauncher.ConnectAsync(endpoint.HttpEndpoint, new ConnectOptions { Timeout = 1500 }));

        StringAssert.Contains(ex.Message, "never finished opening");
    }

    [TestMethod]
    public async Task Connect_WhenTheBrowserNeverAnswers_NamesWhatItWasWaitingFor()
    {
        using var endpoint = new StallingCdpEndpoint(completeHandshake: true);

        var ex = await Assert.ThrowsExceptionAsync<MotusTimeoutException>(async () =>
            await MotusLauncher.ConnectAsync(endpoint.HttpEndpoint, new ConnectOptions { Timeout = 1500 }));

        StringAssert.Contains(ex.Message, "taking over the tabs already open");
    }

    // A hosting service puts the token that lets anyone drive its browser in the path, the query
    // or the user info of the URL it issues, and a test runner prints a connect error into a CI
    // log, where masking only catches the exact string that was stored. Each wait below is made to
    // run out of time with the token in a different place, and the message must still say which
    // endpoint and which stage without carrying any of it. "{0}" is the stalling endpoint's host
    // and port. The form with no path matters on its own: the URL a WebSocket is opened with gains
    // a "/" there, so a copy of it would not match the stored secret.
    private const string Token = "S3CRETTOKEN";

    private const int LeakBudgetMs = 1000;

    [TestMethod]
    [DataRow("ws://{0}?token=" + Token)]
    [DataRow("ws://{0}/devtools/browser/" + Token)]
    [DataRow("ws://user:" + Token + "@{0}/devtools/browser")]
    public async Task Connect_WhenTheWebSocketNeverOpens_LeavesTheTokenOutOfTheMessage(string template)
    {
        using var endpoint = new StallingCdpEndpoint(completeHandshake: false);

        var ex = await ConnectExpectingTimeoutAsync(string.Format(template, Authority(endpoint.WebSocketOrigin)));

        StringAssert.Contains(ex.Message, $"Did not finish connecting to {endpoint.WebSocketOrigin} within");
        StringAssert.Contains(ex.Message, "The WebSocket never finished opening.");
        AssertLeavesOutTheToken(ex);
    }

    [TestMethod]
    [DataRow("ws://{0}?token=" + Token)]
    [DataRow("ws://{0}/devtools/browser/" + Token)]
    [DataRow("ws://user:" + Token + "@{0}/devtools/browser")]
    public async Task Connect_WhenTheBrowserNeverAnswers_LeavesTheTokenOutOfTheMessage(string template)
    {
        using var endpoint = new StallingCdpEndpoint(completeHandshake: true);

        var ex = await ConnectExpectingTimeoutAsync(string.Format(template, Authority(endpoint.WebSocketOrigin)));

        StringAssert.Contains(ex.Message, $"Did not finish connecting to {endpoint.WebSocketOrigin} within");
        StringAssert.Contains(ex.Message, "taking over the tabs already open");
        AssertLeavesOutTheToken(ex);
    }

    [TestMethod]
    [DataRow("http://{0}?token=" + Token)]
    [DataRow("http://{0}/hosted/" + Token)]
    [DataRow("http://user:" + Token + "@{0}")]
    public async Task Connect_WhenTheEndpointNeverOffersAWebSocketUrl_LeavesTheTokenOutOfTheMessage(string template)
    {
        using var endpoint = new StallingCdpEndpoint(completeHandshake: false, offersWebSocketUrl: false);

        var ex = await ConnectExpectingTimeoutAsync(string.Format(template, Authority(endpoint.HttpEndpoint)));

        StringAssert.Contains(ex.Message, $"Did not finish connecting to {endpoint.HttpEndpoint} within");
        StringAssert.Contains(ex.Message, $"{endpoint.HttpEndpoint}/json/version answered without a webSocketDebuggerUrl");
        AssertLeavesOutTheToken(ex);
    }

    [TestMethod]
    [DataRow("?token=" + Token)]
    [DataRow("/devtools/browser/" + Token)]
    public async Task Connect_WhenTheWebSocketItWasGivenNeverOpens_LeavesTheTokenOutOfTheMessage(string webSocketPath)
    {
        using var endpoint = new StallingCdpEndpoint(completeHandshake: false, webSocketPath: webSocketPath);

        var ex = await ConnectExpectingTimeoutAsync(endpoint.HttpEndpoint);

        StringAssert.Contains(ex.Message, $"Did not finish connecting to {endpoint.HttpEndpoint} within");
        StringAssert.Contains(ex.Message, $"It named {endpoint.WebSocketOrigin}, and that WebSocket never finished opening.");
        AssertLeavesOutTheToken(ex);
    }

    [TestMethod]
    [DataRow(DeadEndpoint + "?token=" + Token)]
    [DataRow(DeadEndpoint + "/hosted/" + Token)]
    public async Task WaitForEndpoint_LeavesTheTokenOutOfTheMessage(string httpEndpoint)
    {
        var poller = new CdpEndpointPoller();

        var ex = await Assert.ThrowsExceptionAsync<MotusTimeoutException>(async () =>
            await poller.WaitForEndpointAsync(new Uri(httpEndpoint), PollBudget, CancellationToken.None));

        StringAssert.Contains(ex.Message, $"at {DeadEndpoint}.");
        AssertLeavesOutTheToken(ex);
    }

    private static Task<MotusTimeoutException> ConnectExpectingTimeoutAsync(string endpoint)
        => Assert.ThrowsExceptionAsync<MotusTimeoutException>(async () =>
            await MotusLauncher.ConnectAsync(endpoint, new ConnectOptions { Timeout = LeakBudgetMs }));

    private static string Authority(string origin) => new Uri(origin).Authority;

    private static void AssertLeavesOutTheToken(Exception ex)
        => Assert.IsFalse(
            ex.Message.Contains(Token, StringComparison.OrdinalIgnoreCase),
            $"The message carries the token: {ex.Message}");
}
