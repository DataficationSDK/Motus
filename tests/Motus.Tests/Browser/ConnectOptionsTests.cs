using Motus.Abstractions;

namespace Motus.Tests.Browser;

[TestClass]
public class ConnectOptionsTests
{
    [TestMethod]
    public void Defaults_AdoptExistingTargets()
    {
        var options = new ConnectOptions();

        Assert.IsTrue(options.AdoptExistingTargets);
        Assert.AreEqual(0, options.SlowMo);
        Assert.AreEqual(30_000, options.Timeout);
    }

    [TestMethod]
    public void InitProperties_AreSettable()
    {
        var options = new ConnectOptions
        {
            AdoptExistingTargets = false,
            SlowMo = 250,
            Timeout = 5_000
        };

        Assert.IsFalse(options.AdoptExistingTargets);
        Assert.AreEqual(250, options.SlowMo);
        Assert.AreEqual(5_000, options.Timeout);
    }

    [TestMethod]
    public async Task ConnectAsync_RejectsAnEndpointThatIsNotAUrl()
    {
        await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => MotusLauncher.ConnectAsync("not-an-endpoint", new ConnectOptions()));
    }

    // An endpoint can carry an access token, and one stored as a secret with stray quotation
    // marks around it does not parse. The message says what is wrong with its shape without
    // repeating it, because a test runner prints the message into a CI log.
    [TestMethod]
    [DataRow("\"wss://browser.example.test/devtools/browser?token=S3CRETTOKEN\"", "quotation mark")]
    [DataRow("'wss://browser.example.test/S3CRETTOKEN'", "quotation mark")]
    [DataRow("browser.example.test/S3CRETTOKEN", "no scheme")]
    [DataRow("   ", "empty")]
    [DataRow(null, "empty")]
    public async Task ConnectAsync_RejectsAnEndpointThatIsNotAUrl_WithoutRepeatingIt(string? endpoint, string hint)
    {
        var ex = await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => MotusLauncher.ConnectAsync(endpoint!, new ConnectOptions()));

        StringAssert.Contains(ex.Message, hint);
        Assert.IsFalse(
            ex.Message.Contains("S3CRETTOKEN", StringComparison.OrdinalIgnoreCase),
            $"The message carries the token: {ex.Message}");
        Assert.AreEqual("endpoint", ex.ParamName);
    }

    [TestMethod]
    public async Task ConnectAsync_RejectsAnUnsupportedScheme()
    {
        await Assert.ThrowsExceptionAsync<ArgumentException>(
            () => MotusLauncher.ConnectAsync("file:///tmp/browser", new ConnectOptions()));
    }
}
