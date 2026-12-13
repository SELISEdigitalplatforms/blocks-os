namespace Api.Composition;

/// <summary>Startup checks and values used by <c>Program.cs</c>.</summary>
public static class ApiStartup
{
    /// <summary>
    /// Runtime tokens computed in code rather than read from <c>FrontendRuntime</c> (design §7.4). Empty until an area
    /// that has one folds in (data: <c>__BLOCKS_GRAPHQL_DEPRECATED_SINCE__</c>).
    /// </summary>
    public static IReadOnlyDictionary<string, Func<IConfiguration, string?>> ComputedRuntimeTokens { get; } =
        new Dictionary<string, Func<IConfiguration, string?>>(StringComparer.Ordinal)
        {
            // data: the date GraphQL is deprecated since (DataGateway:GraphQL:DeprecatedSince), trimmed; null when unset.
            ["__BLOCKS_GRAPHQL_DEPRECATED_SINCE__"] = Api.Composition.Data.FrontendRuntimeValues.GraphQLDeprecatedSince,
            // shell: genesis's header switcher shows only the external apps (the areas have the console's own launcher).
            ["__BLOCKS_ALLOWED_SERVICES__"] = Api.Composition.Data.FrontendRuntimeValues.AllowedServices,
            // localization: whether the Configure page shows the AI translation card (Ai:ModelSelectionEnabled of its view).
            ["__BLOCKS_LOCALIZATION_AI_MODEL_SELECTION__"] = Api.Composition.Localization.LocalizationRuntimeValues.AiModelSelection,
        };

    /// <summary>
    /// Fails startup when <c>SwaggerOptions:PathBase</c> is set. The area form limits run after an early
    /// <c>UseRouting()</c> that sees the path before Genesis's <c>UsePathBase</c>; with a path base they would match
    /// nothing and every area would silently fall back to the default form limits.
    /// </summary>
    public static void EnsureNoSwaggerPathBase(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var pathBase = configuration["SwaggerOptions:PathBase"];
        if (!string.IsNullOrWhiteSpace(pathBase))
        {
            throw new InvalidOperationException(
                $"SwaggerOptions:PathBase is '{pathBase}'. The Api must not set a path base: the per-area form limits "
                + "(UseAreaFormLimits) run before Genesis's UsePathBase and would stop applying.");
        }
    }
}
