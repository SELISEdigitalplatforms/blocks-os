using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EndpointSnapshot;

/// <summary>One endpoint an old Api serves. <c>Template</c> is the full route as served today, without a leading slash.</summary>
public sealed record SnapshotEndpoint(string Area, string Method, string Template, bool Anonymous, string Source);

/// <summary>
/// Reads controller source (syntax only, no compilation) and reproduces the route templates ASP.NET serves.
///
/// Route rules reproduced:
/// <list type="bullet">
/// <item>Genesis <c>ApiRoutePrefixConvention</c> (and each host's own <c>GlobalApiRoutePrefixConvention</c>, which agree
/// for every controller in the five repos): every class-level <c>[Route]</c> becomes <c>api/&lt;route&gt;</c>, a leading
/// <c>api/</c> in the route is not doubled. A controller with no class-level <c>[Route]</c> is not touched. The
/// convention only rewrites controller selectors, never action selectors.</item>
/// <item>An action template starting with <c>~/</c> or <c>/</c> is absolute: it ignores the class route and gets no prefix.</item>
/// <item>Tokens: <c>[controller]</c> is the class name minus <c>Controller</c>; <c>[action]</c> is <c>[ActionName]</c>
/// or the method name minus <c>Async</c> (MVC's SuppressAsyncSuffixInActionNames).</item>
/// <item>Pass <c>routePrefix: null</c> for a host that does not use the convention (the mailbox sync host).</item>
/// </list>
///
/// Anonymous rule (what a client experiences, mirroring Genesis's <c>JwtBearerAuthenticationExtension</c>, which treats an
/// endpoint with no <c>IAuthorizeData</c> as public): <c>[AllowAnonymous]</c> on the action or the class wins and gives
/// true. Otherwise <c>[Authorize]</c> or <c>[ProtectedEndPoint]</c> on the action or the class gives false. With neither,
/// the endpoint is public (true). <c>[NotifierOptionalToken]</c> is IAuthorizeData only to make Genesis read a token that
/// is optional on those actions, so it does not make them protected.
/// </summary>
public static class RouteExtractor
{
    private static readonly string[] HttpVerbs = ["Get", "Post", "Put", "Delete", "Patch", "Head", "Options"];
    private static readonly HashSet<string> AuthRequiringAttributes = ["Authorize", "ProtectedEndPoint"];

    /// <summary>Qualified <c>Class.Field</c> string constants of the given sources, so a controller can use another file's constant.</summary>
    public static IReadOnlyDictionary<string, string> CollectConstants(IEnumerable<string> sources, IReadOnlyDictionary<string, string>? seed = null)
    {
        var pending = new List<(string Key, string Owner, ExpressionSyntax Expr)>();
        foreach (var source in sources)
        {
            pending.AddRange(FindConstants(CSharpSyntaxTree.ParseText(source).GetRoot()));
        }

        return Resolve(pending, seed);
    }

    public static IEnumerable<SnapshotEndpoint> Extract(
        string csharpSource,
        string area = "",
        string sourcePath = "",
        IReadOnlyDictionary<string, string>? constants = null,
        string? routePrefix = "api")
    {
        var root = CSharpSyntaxTree.ParseText(csharpSource).GetRoot();
        var table = Resolve(FindConstants(root), constants);
        var result = new List<SnapshotEndpoint>();

        foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (!IsController(cls))
            {
                continue;
            }

            result.AddRange(ExtractController(cls, area, sourcePath, table, routePrefix));
        }

        return result;
    }

    private static IEnumerable<SnapshotEndpoint> ExtractController(
        ClassDeclarationSyntax cls, string area, string sourcePath, IReadOnlyDictionary<string, string> constants, string? routePrefix)
    {
        var className = cls.Identifier.Text;
        var controllerName = className.EndsWith("Controller", StringComparison.Ordinal) ? className[..^"Controller".Length] : className;
        var source = string.IsNullOrEmpty(sourcePath) ? className : $"{sourcePath} ({className})";

        var classAttributes = Attributes(cls.AttributeLists).ToList();
        var classRoutes = classAttributes
            .Where(a => Name(a) == "Route")
            .Select(a => EvalRequired(PositionalArgument(a, 0) ?? NamedArgument(a, "Template"), className, constants) ?? string.Empty)
            .Select(t => ApplyPrefix(t, routePrefix))
            .ToList();
        var classAllowsAnonymous = classAttributes.Any(a => Name(a) == "AllowAnonymous");
        var classRequiresAuth = classAttributes.Any(a => AuthRequiringAttributes.Contains(Name(a)));

        foreach (var method in cls.Members.OfType<MethodDeclarationSyntax>())
        {
            if (!method.Modifiers.Any(SyntaxKind.PublicKeyword) || method.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                continue;
            }

            var methodAttributes = Attributes(method.AttributeLists).ToList();
            if (methodAttributes.Any(a => Name(a) == "NonAction"))
            {
                continue;
            }

            var actionName = ActionName(method, methodAttributes);
            var anonymous = IsAnonymous(methodAttributes, classAllowsAnonymous, classRequiresAuth);
            var routes = new List<(string Method, string? Template)>();

            foreach (var attribute in methodAttributes)
            {
                var name = Name(attribute);
                var verb = HttpVerbs.FirstOrDefault(v => name == "Http" + v);
                if (verb is not null)
                {
                    var template = EvalRequired(PositionalArgument(attribute, 0) ?? NamedArgument(attribute, "Template"), className, constants);
                    routes.Add((verb.ToUpperInvariant(), template));
                }
                else if (name == "AcceptVerbs")
                {
                    var template = EvalRequired(NamedArgument(attribute, "Route"), className, constants);
                    var verbs = attribute.ArgumentList!.Arguments
                        .Where(x => x.NameEquals is null)
                        .Select(x => EvalRequired(x.Expression, className, constants)!.ToUpperInvariant());
                    routes.AddRange(verbs.Select(v => (v, template)));
                }
                else if (name == "Route")
                {
                    throw new NotSupportedException($"{className}.{method.Identifier.Text}: [Route] on an action is not handled; extend RouteExtractor.");
                }
            }

            foreach (var (httpMethod, template) in routes)
            {
                foreach (var full in FullTemplates(template, classRoutes))
                {
                    var resolved = full
                        .Replace("[controller]", controllerName, StringComparison.Ordinal)
                        .Replace("[action]", actionName, StringComparison.Ordinal);
                    yield return new SnapshotEndpoint(area, httpMethod, resolved, anonymous, source);
                }
            }
        }
    }

    private static IEnumerable<string> FullTemplates(string? actionTemplate, List<string> classRoutes)
    {
        if (actionTemplate is not null && (actionTemplate.StartsWith("~/", StringComparison.Ordinal) || actionTemplate.StartsWith('/')))
        {
            yield return actionTemplate.TrimStart('~').Trim('/');
            yield break;
        }

        if (classRoutes.Count == 0)
        {
            // Without a class route and without an action template there is no attribute route at all
            // (conventional routing), which these hosts never map.
            if (!string.IsNullOrEmpty(actionTemplate))
            {
                yield return actionTemplate.Trim('/');
            }

            yield break;
        }

        foreach (var classRoute in classRoutes)
        {
            yield return string.IsNullOrEmpty(actionTemplate)
                ? classRoute
                : string.Join('/', new[] { classRoute, actionTemplate.Trim('/') }.Where(s => s.Length > 0));
        }
    }

    private static string ApplyPrefix(string classRoute, string? routePrefix)
    {
        if (classRoute.StartsWith("~/", StringComparison.Ordinal) || classRoute.StartsWith('/'))
        {
            throw new NotSupportedException($"Absolute class route '{classRoute}' is not handled; extend RouteExtractor.");
        }

        var trimmed = classRoute.Trim('/');
        if (string.IsNullOrEmpty(routePrefix))
        {
            return trimmed;
        }

        // Genesis ApiRoutePrefixConvention.RemoveLeadingApiPrefix: a route already starting with api/ is not doubled.
        if (trimmed.Equals("api", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = string.Empty;
        }
        else if (trimmed.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[4..];
        }

        return string.IsNullOrEmpty(trimmed) ? routePrefix : routePrefix + "/" + trimmed;
    }

    private static bool IsAnonymous(List<AttributeSyntax> method, bool classAllowsAnonymous, bool classRequiresAuth)
    {
        if (classAllowsAnonymous || method.Any(a => Name(a) == "AllowAnonymous"))
        {
            return true;
        }

        return !(classRequiresAuth || method.Any(a => AuthRequiringAttributes.Contains(Name(a))));
    }

    private static string ActionName(MethodDeclarationSyntax method, List<AttributeSyntax> attributes)
    {
        var custom = attributes.FirstOrDefault(a => Name(a) == "ActionName");
        if (custom is not null && PositionalArgument(custom, 0) is LiteralExpressionSyntax literal)
        {
            return literal.Token.ValueText;
        }

        var name = method.Identifier.Text;
        return name.EndsWith("Async", StringComparison.Ordinal) && name.Length > "Async".Length ? name[..^"Async".Length] : name;
    }

    private static bool IsController(ClassDeclarationSyntax cls)
    {
        if (cls.Modifiers.Any(SyntaxKind.AbstractKeyword))
        {
            return false;
        }

        var baseNames = cls.BaseList?.Types.Select(t => t.Type.ToString()) ?? [];
        return Attributes(cls.AttributeLists).Any(a => Name(a) == "ApiController")
            || baseNames.Any(b => b.EndsWith("ControllerBase", StringComparison.Ordinal) || b == "Controller")
            || cls.Identifier.Text.EndsWith("Controller", StringComparison.Ordinal);
    }

    private static IEnumerable<AttributeSyntax> Attributes(SyntaxList<AttributeListSyntax> lists) =>
        lists.SelectMany(l => l.Attributes);

    private static string Name(AttributeSyntax attribute)
    {
        var text = attribute.Name.ToString();
        var simple = text[(text.LastIndexOf('.') + 1)..];
        return simple.EndsWith("Attribute", StringComparison.Ordinal) ? simple[..^"Attribute".Length] : simple;
    }

    private static ExpressionSyntax? PositionalArgument(AttributeSyntax attribute, int index) =>
        attribute.ArgumentList?.Arguments.Where(a => a.NameEquals is null).ElementAtOrDefault(index)?.Expression;

    private static ExpressionSyntax? NamedArgument(AttributeSyntax attribute, string name) =>
        attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.Text == name)?.Expression;

    private static IEnumerable<(string Key, string Owner, ExpressionSyntax Expr)> FindConstants(SyntaxNode root)
    {
        foreach (var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>().Where(f => f.Modifiers.Any(SyntaxKind.ConstKeyword)))
        {
            if (field.Parent is not TypeDeclarationSyntax owner)
            {
                continue;
            }

            foreach (var variable in field.Declaration.Variables.Where(v => v.Initializer is not null))
            {
                yield return ($"{owner.Identifier.Text}.{variable.Identifier.Text}", owner.Identifier.Text, variable.Initializer!.Value);
            }
        }
    }

    private static Dictionary<string, string> Resolve(
        IEnumerable<(string Key, string Owner, ExpressionSyntax Expr)> constants, IReadOnlyDictionary<string, string>? seed)
    {
        var resolved = new Dictionary<string, string>(seed ?? new Dictionary<string, string>());
        var pending = constants.ToList();
        bool progress;
        do
        {
            progress = false;
            foreach (var item in pending.ToList())
            {
                var value = Eval(item.Expr, item.Owner, resolved);
                if (value is not null)
                {
                    resolved[item.Key] = value;
                    pending.Remove(item);
                    progress = true;
                }
            }
        }
        while (progress && pending.Count > 0);

        return resolved;
    }

    private static string? EvalRequired(ExpressionSyntax? expr, string owner, IReadOnlyDictionary<string, string> constants) =>
        expr is null ? null : Eval(expr, owner, constants)
            ?? throw new NotSupportedException($"Cannot resolve route expression '{expr}' in {owner}; pass the file that declares the constant or extend RouteExtractor.");

    /// <summary>Evaluates a string expression made of literals, constants and concatenation; throws when a route cannot be resolved.</summary>
    private static string? Eval(ExpressionSyntax? expr, string owner, IReadOnlyDictionary<string, string> constants)
    {
        switch (expr)
        {
            case null:
                return null;
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                return literal.Token.ValueText;
            case ParenthesizedExpressionSyntax paren:
                return Eval(paren.Expression, owner, constants);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression):
                var left = Eval(binary.Left, owner, constants);
                var right = Eval(binary.Right, owner, constants);
                return left is null || right is null ? null : left + right;
            case IdentifierNameSyntax id:
                return constants.TryGetValue($"{owner}.{id.Identifier.Text}", out var own) ? own : null;
            case MemberAccessExpressionSyntax member:
                var type = member.Expression.ToString().Split('.').Last();
                return constants.TryGetValue($"{type}.{member.Name.Identifier.Text}", out var other) ? other : null;
            case InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } } nameOf:
                return nameOf.ArgumentList.Arguments.Single().Expression.ToString().Split('.').Last();
            default:
                return null;
        }
    }
}
