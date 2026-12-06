using Motus.Abstractions;
using Motus.Recorder.ActionCapture;

namespace Motus.Recorder.Tests.ActionCapture;

[TestClass]
public class RecorderScriptTests
{
    private sealed class CustomStrategy : ISelectorStrategy
    {
        public string StrategyName => "data-qa";
        public int Priority => 50;

        public Task<IReadOnlyList<IElementHandle>> ResolveAsync(
            string selector, IFrame frame, bool pierceShadow = true, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<IElementHandle>>([]);

        public Task<string?> GenerateSelector(IElementHandle element, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    [TestMethod]
    public void GetSource_RunsEachInPageGeneratorInsideTheEvent_AndNoOtherStrategy()
    {
        var role = new RoleSelectorStrategy();
        var testId = new TestIdSelectorStrategy("data-test");
        var strategies = new ISelectorStrategy[] { new CustomStrategy(), testId, role };

        var source = RecorderScript.GetSource("__binding__", strategies);

        StringAssert.Contains(source, "[\"role\", " + role.GeneratorFunction + "],");
        StringAssert.Contains(source, "[\"data-test\", " + testId.GeneratorFunction + "],");
        Assert.IsFalse(source.Contains("\"data-qa\""), "A strategy that builds its selector outside the page cannot run in it.");
        StringAssert.Contains(source, "targetId: takeCapture(e.target)");
    }

    [TestMethod]
    public void TestIdGenerator_ReadsTheConfiguredAttribute()
    {
        var testId = new TestIdSelectorStrategy("data-\"odd\"");

        StringAssert.Contains(testId.GeneratorFunction, "this.getAttribute(\"data-\\u0022odd\\u0022\")");
        Assert.AreEqual("data-\"odd\"=save", testId.ToSelector("save"));
        Assert.IsNull(testId.ToSelector(null));
    }

    [TestMethod]
    public void RoleToSelector_FormatsWhatTheGeneratorReturns()
    {
        var role = new RoleSelectorStrategy();

        Assert.AreEqual("role=button[name=\"Copy\"]", role.ToSelector("button\tCopy"));
        Assert.AreEqual("role=button", role.ToSelector("button\t"));
        Assert.IsNull(role.ToSelector(null));
    }
}
