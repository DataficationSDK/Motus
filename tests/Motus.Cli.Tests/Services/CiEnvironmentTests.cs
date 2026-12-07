using Motus.Cli.Services;

namespace Motus.Cli.Tests.Services;

[TestClass]
public class CiEnvironmentTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] variables)
        => name => variables.FirstOrDefault(v => v.Name == name).Value;

    [TestMethod]
    [DataRow("true")]
    [DataRow("1")]
    [DataRow("yes")]
    [DataRow("woodpecker")]
    public void CI_SetToAValue_IsDetected(string value)
        => Assert.IsTrue(CiEnvironment.IsDetected(Env(("CI", value))));

    [TestMethod]
    [DataRow("")]
    [DataRow("  ")]
    [DataRow("false")]
    [DataRow("FALSE")]
    [DataRow("0")]
    public void CI_EmptyFalseOrZero_IsNotDetected(string value)
        => Assert.IsFalse(CiEnvironment.IsDetected(Env(("CI", value))));

    [TestMethod]
    public void TF_BUILD_IsDetected()
        => Assert.IsTrue(CiEnvironment.IsDetected(Env(("TF_BUILD", "True"))));

    [TestMethod]
    public void NeitherVariable_IsNotDetected()
        => Assert.IsFalse(CiEnvironment.IsDetected(_ => null));
}
