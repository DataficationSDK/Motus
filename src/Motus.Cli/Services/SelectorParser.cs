using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.FileSystemGlobbing.Abstractions;
using Motus.Abstractions;

namespace Motus.Cli.Services;

/// <summary>
/// Statically parses Motus locator calls from C# source files using Roslyn,
/// without requiring a live browser session. Used by selector-maintenance
/// commands (e.g. <c>motus check-selectors</c>) to discover the selectors
/// referenced by a test suite.
/// </summary>
internal static class SelectorParser
{
    // The parameters of each locator method, in order. Arguments are bound to them by name or
    // by position, as the compiler binds them, so a call reads the same whichever form the
    // test author wrote it in.
    private static readonly Dictionary<string, string[]> LocatorMethods = new(StringComparer.Ordinal)
    {
        ["Locator"] = ["selector", "options"],
        ["GetByRole"] = ["role", "name"],
        ["GetByText"] = ["text", "exact"],
        ["GetByTestId"] = ["testId"],
        ["GetByLabel"] = ["text", "exact"],
        ["GetByPlaceholder"] = ["text", "exact"],
        ["GetByAltText"] = ["text", "exact"],
        ["GetByTitle"] = ["text", "exact"],
    };

    /// <summary>
    /// Parses a single C# source string and returns every Motus locator call found.
    /// </summary>
    /// <param name="source">The C# source text.</param>
    /// <param name="sourceFile">
    /// Path to associate with each <see cref="ParsedSelector"/> (recorded verbatim).
    /// Pass an absolute path so downstream consumers don't need to re-resolve.
    /// </param>
    internal static SelectorParseResult ParseSource(string source, string sourceFile)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFile);

        var selectors = new List<ParsedSelector>();
        var warnings = new List<SelectorParseWarning>();

        var tree = CSharpSyntaxTree.ParseText(source, path: sourceFile);
        var root = tree.GetRoot();

        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax member)
                continue;

            var methodName = member.Name.Identifier.ValueText;
            if (!LocatorMethods.TryGetValue(methodName, out var parameters))
                continue;

            var args = invocation.ArgumentList.Arguments;
            var bound = BindArguments(args, parameters, out var unbound);
            if (!bound.TryGetValue(parameters[0], out var firstArgument))
                continue;

            var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            string value;
            var isInterpolated = false;

            switch (firstArgument.Expression)
            {
                case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                    value = literal.Token.ValueText;
                    break;

                case InvocationExpressionSyntax nameofInvoke when IsNameofInvocation(nameofInvoke):
                    var nameofValue = ExtractNameofValue(nameofInvoke);
                    if (nameofValue is null)
                    {
                        warnings.Add(new SelectorParseWarning(
                            sourceFile, line,
                            $"selector argument to '{methodName}' uses an unrecognized 'nameof' form."));
                        continue;
                    }
                    value = nameofValue;
                    break;

                case InterpolatedStringExpressionSyntax interpolated:
                    value = RenderInterpolationTemplate(interpolated);
                    isInterpolated = true;
                    warnings.Add(new SelectorParseWarning(
                        sourceFile, line,
                        $"selector argument to '{methodName}' is an interpolated string and cannot be validated statically."));
                    break;

                case MemberAccessExpressionSyntax memberArg:
                    value = memberArg.ToString();
                    break;

                default:
                    warnings.Add(new SelectorParseWarning(
                        sourceFile, line,
                        $"selector argument to '{methodName}' is not a static expression and was skipped."));
                    continue;
            }

            var selector = new ParsedSelector(value, methodName, sourceFile, line, isInterpolated);
            if (args.Count > 1)
            {
                selector = ReadLaterArguments(selector, parameters, bound, unbound, args, firstArgument);
                if (selector.SkipReason is not null && !isInterpolated)
                {
                    warnings.Add(new SelectorParseWarning(
                        sourceFile, line,
                        selector.CheckWithoutLaterArguments
                            ? $"{selector.SkipReason}; the call is checked without its later arguments, and reported broken if it then matches nothing, skipped otherwise."
                            : $"{selector.SkipReason}; the call was skipped."));
                }
            }

            selectors.Add(selector);
        }

        return new SelectorParseResult(selectors, warnings);
    }

    /// <summary>
    /// Resolves <paramref name="globPattern"/> against <paramref name="baseDirectory"/>,
    /// reads each matching <c>.cs</c> file, and aggregates the parse results.
    /// </summary>
    internal static async Task<SelectorParseResult> ParseGlobAsync(
        string globPattern, string baseDirectory, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(globPattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);

        if (!Directory.Exists(baseDirectory))
            return new SelectorParseResult(Array.Empty<ParsedSelector>(), Array.Empty<SelectorParseWarning>());

        var matcher = new Matcher();
        matcher.AddInclude(globPattern);

        var directoryInfo = new DirectoryInfoWrapper(new DirectoryInfo(baseDirectory));
        var match = matcher.Execute(directoryInfo);

        var selectors = new List<ParsedSelector>();
        var warnings = new List<SelectorParseWarning>();

        foreach (var file in match.Files)
        {
            ct.ThrowIfCancellationRequested();

            var fullPath = Path.GetFullPath(Path.Combine(baseDirectory, file.Path));
            var source = await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
            var result = ParseSource(source, fullPath);

            selectors.AddRange(result.Selectors);
            warnings.AddRange(result.Warnings);
        }

        return new SelectorParseResult(selectors, warnings);
    }

    private static bool IsNameofInvocation(InvocationExpressionSyntax invocation) =>
        invocation.Expression is IdentifierNameSyntax id
        && id.Identifier.ValueText == "nameof"
        && invocation.ArgumentList.Arguments.Count == 1;

    private static string? ExtractNameofValue(InvocationExpressionSyntax nameofInvocation)
    {
        var arg = nameofInvocation.ArgumentList.Arguments[0].Expression;
        return arg switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => null,
        };
    }

    // Binds each argument to its parameter, by its name when it has one and by its position
    // otherwise. The first argument that binds to no parameter, or to one already bound, is
    // returned in unbound.
    private static Dictionary<string, ArgumentSyntax> BindArguments(
        SeparatedSyntaxList<ArgumentSyntax> args, string[] parameters, out ArgumentSyntax? unbound)
    {
        var bound = new Dictionary<string, ArgumentSyntax>(StringComparer.Ordinal);
        unbound = null;
        for (var i = 0; i < args.Count; i++)
        {
            var parameter = args[i].NameColon?.Name.Identifier.ValueText
                ?? (i < parameters.Length ? parameters[i] : null);
            if (parameter is null || Array.IndexOf(parameters, parameter) < 0 || !bound.TryAdd(parameter, args[i]))
                unbound ??= args[i];
        }
        return bound;
    }

    // Reads the arguments after the first: the name of GetByRole, the exact of the text
    // methods and the options of Locator. These narrow what the call matches, so one the
    // parser cannot read means the call cannot be checked as written. Whatever its value, it
    // cannot widen the call, short of options that turn shadow piercing off, which the runner
    // allows for, so the call can still be checked without it for a broken verdict. An
    // argument the method has no parameter for could mean anything, so it allows none.
    private static ParsedSelector ReadLaterArguments(
        ParsedSelector selector,
        string[] parameters,
        Dictionary<string, ArgumentSyntax> bound,
        ArgumentSyntax? unbound,
        SeparatedSyntaxList<ArgumentSyntax> args,
        ArgumentSyntax firstArgument)
    {
        var method = selector.LocatorMethod;
        selector = selector with
        {
            Arguments = string.Join(", ", args.Where(a => a != firstArgument).Select(a => CollapseWhitespace(a.ToString()))),
        };

        if (unbound is not null)
        {
            return selector with
            {
                SkipReason = $"'{method}' has no parameter for the argument '{CollapseWhitespace(unbound.ToString())}'",
            };
        }

        string? skipReason = null;
        for (var i = 1; i < parameters.Length && skipReason is null; i++)
        {
            if (!bound.TryGetValue(parameters[i], out var argument))
                continue;

            var expression = argument.Expression;
            switch (parameters[i])
            {
                case "name":
                    if (TryReadString(expression, out var name))
                        selector = selector with { Name = name };
                    else
                        skipReason = $"'name' argument to '{method}' cannot be read statically";
                    break;

                case "exact":
                    if (TryReadBool(expression, out var exact))
                        selector = selector with { Exact = exact };
                    else
                        skipReason = $"'exact' argument to '{method}' cannot be read statically";
                    break;

                case "options":
                    skipReason = ReadLocatorOptions(expression, out var options);
                    selector = selector with { Options = options };
                    break;
            }
        }

        return skipReason is null
            ? selector
            : selector with { SkipReason = skipReason, CheckWithoutLaterArguments = true };
    }

    // Reads a LocatorOptions written inline as an object initializer. HasText and PierceShadow
    // change what the locator matches and are read; Timeout changes only how long an action
    // waits and is ignored. Has and HasNot take another locator, which this parser does not
    // follow. Returns the reason the options cannot be read, or null when they were read.
    private static string? ReadLocatorOptions(ExpressionSyntax expression, out LocatorOptions? options)
    {
        const string unreadable = "'options' argument to 'Locator' cannot be read statically";
        options = null;

        if (expression.IsKind(SyntaxKind.NullLiteralExpression))
            return null;

        InitializerExpressionSyntax? initializer;
        ArgumentListSyntax? constructorArguments;
        switch (expression)
        {
            case ImplicitObjectCreationExpressionSyntax implicitNew:
                initializer = implicitNew.Initializer;
                constructorArguments = implicitNew.ArgumentList;
                break;
            case ObjectCreationExpressionSyntax explicitNew when IsLocatorOptionsType(explicitNew.Type):
                initializer = explicitNew.Initializer;
                constructorArguments = explicitNew.ArgumentList;
                break;
            default:
                return unreadable;
        }

        if (constructorArguments is { Arguments.Count: > 0 })
            return unreadable;
        if (initializer is not null && !initializer.IsKind(SyntaxKind.ObjectInitializerExpression))
            return unreadable;

        string? hasText = null;
        bool? pierceShadow = null;
        foreach (var member in initializer?.Expressions ?? default)
        {
            if (member is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax property } assignment)
                return unreadable;

            var propertyName = property.Identifier.ValueText;
            switch (propertyName)
            {
                case nameof(LocatorOptions.HasText):
                    if (!TryReadString(assignment.Right, out hasText))
                        return $"'{propertyName}' option to 'Locator' cannot be read statically";
                    break;
                case nameof(LocatorOptions.PierceShadow):
                    if (!TryReadBool(assignment.Right, out pierceShadow))
                        return $"'{propertyName}' option to 'Locator' cannot be read statically";
                    break;
                case nameof(LocatorOptions.Timeout):
                    break;
                default:
                    return $"'{propertyName}' option to 'Locator' cannot be read statically";
            }
        }

        if (hasText is not null || pierceShadow is not null)
            options = new LocatorOptions { HasText = hasText, PierceShadow = pierceShadow };
        return null;
    }

    private static bool IsLocatorOptionsType(TypeSyntax type) => type switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText == nameof(LocatorOptions),
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText == nameof(LocatorOptions),
        _ => false,
    };

    private static bool TryReadString(ExpressionSyntax expression, out string? value)
    {
        value = null;
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                value = literal.Token.ValueText;
                return true;
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NullLiteralExpression):
                return true;
            case InvocationExpressionSyntax nameofInvoke when IsNameofInvocation(nameofInvoke):
                value = ExtractNameofValue(nameofInvoke);
                return value is not null;
            default:
                return false;
        }
    }

    private static bool TryReadBool(ExpressionSyntax expression, out bool? value)
    {
        value = expression.Kind() switch
        {
            SyntaxKind.TrueLiteralExpression => true,
            SyntaxKind.FalseLiteralExpression => false,
            _ => null,
        };
        return value is not null || expression.IsKind(SyntaxKind.NullLiteralExpression);
    }

    private static string CollapseWhitespace(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string RenderInterpolationTemplate(InterpolatedStringExpressionSyntax interpolated)
    {
        var buffer = new System.Text.StringBuilder();
        foreach (var content in interpolated.Contents)
        {
            switch (content)
            {
                case InterpolatedStringTextSyntax text:
                    buffer.Append(text.TextToken.ValueText);
                    break;
                case InterpolationSyntax:
                    buffer.Append("{…}");
                    break;
            }
        }
        return buffer.ToString();
    }
}
