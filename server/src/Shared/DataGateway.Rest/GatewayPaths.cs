namespace DataGateway.Rest;

/// <summary>
/// The two spellings of the Data Gateway's path (design §7.1). The Api serves the area at <see cref="Prefix"/>
/// (<c>/api/data/gateway</c>), so that is what a request is parsed against. Text sent to callers (the <c>Location</c>
/// header, problem details) keeps <see cref="PublicPrefix"/> (<c>/api/gateway</c>), the path the old data host
/// served: response bodies do not change, and the URL still works through the data host alias.
/// </summary>
public static class GatewayPaths
{
    /// <summary>The path requests arrive at in the Api; the one the REST and GraphQL routes are parsed against.</summary>
    public const string Prefix = "/api/data/gateway";

    /// <summary>The path the old data host served; used in text returned to callers.</summary>
    public const string PublicPrefix = "/api/gateway";
}
