namespace Motus;

/// <summary>
/// Names a browser endpoint in an error message without what lets anyone drive the browser.
/// </summary>
/// <remarks>
/// A browser's WebSocket path is its key, and a hosting service puts an access token in the
/// path, the query or the user info of the URL it issues. Connect errors are printed by test
/// runners into CI logs, where masking a secret only works on the exact string that was stored,
/// so a copy of the URL that differs by a character is printed in full. Errors therefore name an
/// endpoint by scheme, host and port alone, which still says which browser and which stage, and
/// follows the same rule as the protocol log.
/// </remarks>
internal static class EndpointDescription
{
    /// <summary>
    /// The scheme, host and port of an endpoint, with the port left out when it is the scheme's
    /// default: <c>http://127.0.0.1:9222</c> or <c>wss://browser.example.com</c>.
    /// </summary>
    internal static string Describe(Uri endpoint)
        => $"{endpoint.Scheme}://{endpoint.Authority}";

    /// <summary>
    /// Says why an endpoint that is not a URL at all was not accepted, without repeating it.
    /// </summary>
    /// <remarks>
    /// The string a caller passed cannot be shown even in part, because without a parse there is
    /// no telling which part is the token. What can be said is the shape of the common mistakes.
    /// </remarks>
    internal static string DescribeInvalid(string? endpoint)
    {
        var trimmed = endpoint?.Trim() ?? string.Empty;
        var hint = trimmed.Length == 0
            ? " The endpoint is empty."
            : trimmed[0] is '"' or '\'' || trimmed[^1] is '"' or '\''
                ? " It begins or ends with a quotation mark, which is often left over from where it was stored."
                : !trimmed.Contains("://", StringComparison.Ordinal)
                    ? " It has no scheme, such as ws:// or http://."
                    : string.Empty;

        return "The browser endpoint is not a valid URL, and is not repeated here because it can carry "
               + "an access token. Expected a CDP WebSocket URL or an HTTP debugging endpoint such as "
               + $"http://127.0.0.1:9222.{hint}";
    }
}
