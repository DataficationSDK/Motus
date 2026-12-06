using Motus.Abstractions;

namespace Motus.Cli.Services;

/// <summary>
/// Maps a <see cref="ParsedSelector"/> to the matching <see cref="IPage"/> locator
/// factory call so <c>check-selectors</c> can exercise selectors against a live page
/// using the same method the test code uses.
/// </summary>
internal static class LocatorDispatcher
{
    internal static ILocator Dispatch(IPage page, ParsedSelector selector)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(selector);

        // Pass the later arguments too: without them the locator is broader than the one the
        // test runs, and its match count says nothing about whether the test will find its element.
        var arg = selector.Selector;
        var exact = selector.Exact;
        return selector.LocatorMethod switch
        {
            "GetByRole"        => page.GetByRole(NormalizeRole(arg), selector.Name),
            "GetByText"        => page.GetByText(arg, exact),
            "GetByLabel"       => page.GetByLabel(arg, exact),
            "GetByPlaceholder" => page.GetByPlaceholder(arg, exact),
            "GetByTestId"      => page.GetByTestId(arg),
            "GetByTitle"       => page.GetByTitle(arg, exact),
            "GetByAltText"     => page.GetByAltText(arg, exact),
            _                  => page.Locator(arg, selector.Options),
        };
    }

    // The call with only its first argument, for a call whose later arguments cannot all be read.
    // A Locator call is built with the given shadow-piercing setting, since an options object
    // that cannot be read may set it either way.
    internal static ILocator DispatchWithoutLaterArguments(IPage page, ParsedSelector selector, bool pierceShadow)
    {
        ArgumentNullException.ThrowIfNull(selector);

        return Dispatch(page, selector with
        {
            Name = null,
            Exact = null,
            Options = pierceShadow ? null : new LocatorOptions { PierceShadow = false },
        });
    }

    // The Roslyn parser captures member-access expressions verbatim, so a
    // call like GetByRole(AriaRole.Button) becomes the selector string
    // "AriaRole.Button". IPage.GetByRole takes a plain ARIA role string
    // ("button"), so strip the enum prefix and lowercase the remainder.
    internal static string NormalizeRole(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return raw;

        var dot = raw.LastIndexOf('.');
        var name = dot >= 0 ? raw[(dot + 1)..] : raw;
        return name.ToLowerInvariant();
    }
}
