namespace Motus.Runner.Services.Execution;

/// <summary>
/// What a test framework means by the exception a test ends with. Not every exception is a
/// failure: NUnit ends a test that calls <c>Assert.Pass</c> with one, and a test that skips itself
/// while it runs, through <c>Assert.Ignore</c>, <c>Assert.Inconclusive</c> or an assumption that does
/// not hold, ends with one too. The types are recognized by name, so that the runners need no
/// reference to the frameworks.
/// </summary>
internal static class FrameworkOutcomes
{
    private const string NUnitSuccess = "NUnit.Framework.SuccessException";

    private static readonly HashSet<string> s_skipTypes = new(StringComparer.Ordinal)
    {
        "NUnit.Framework.IgnoreException",
        "NUnit.Framework.InconclusiveException",
        "Microsoft.VisualStudio.TestTools.UnitTesting.AssertInconclusiveException",
    };

    /// <summary>True for NUnit's <c>Assert.Pass</c>, which ends the test as passed.</summary>
    public static bool IsPass(Exception exception) => exception.GetType().FullName == NUnitSuccess;

    /// <summary>
    /// True when <paramref name="exception"/> skips the test, including when it ends the class setup
    /// that the test's whole class depends on.
    /// </summary>
    public static bool IsSkip(Exception exception)
        => s_skipTypes.Contains(exception.GetType().FullName ?? "")
           || exception is TestClassSetupException { InnerException: { } inner } && s_skipTypes.Contains(inner.GetType().FullName ?? "");

    /// <summary>
    /// The message NUnit and MSTest give an exception from test code in their own reports: the
    /// message alone for an NUnit assertion, which says what failed, and the type and the message
    /// for anything else.
    /// </summary>
    public static string Describe(Exception exception, string separator)
    {
        for (var type = exception.GetType(); type is not null; type = type.BaseType)
        {
            if (type.FullName == "NUnit.Framework.ResultStateException")
                return exception.Message;
        }

        return $"{exception.GetType().FullName}{separator}{exception.Message}";
    }
}
