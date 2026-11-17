namespace Api.Composition.Logic;

/// <summary>Request paths of the logic area as text returned to callers.</summary>
public static class LogicPaths
{
    private const string AreaPrefix = "/api/logic/";

    /// <summary>
    /// The path an old logic-host caller saw for this request (<c>/api/logic/fn/x</c> → <c>/api/fn/x</c>), for text in a
    /// response body (the <c>instance</c> of a function's or proxy's error): bodies do not change (Global Constraints),
    /// as data keeps <c>/api/gateway</c> in its problem details.
    /// </summary>
    public static string ForCaller(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.StartsWith(AreaPrefix, StringComparison.OrdinalIgnoreCase) ? "/api/" + path[AreaPrefix.Length..] : path;
    }
}
