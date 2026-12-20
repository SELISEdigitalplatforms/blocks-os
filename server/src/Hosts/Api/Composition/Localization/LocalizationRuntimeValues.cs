using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Localization.DomainService.Services;

namespace Api.Composition.Localization;

/// <summary>Localization values the host injects into the console's <c>runtime-config.js</c>.</summary>
public static class LocalizationRuntimeValues
{
    /// <summary>
    /// <c>BLOCKS_LOCALIZATION_AI_MODEL_SELECTION</c>: <c>"true"</c> or <c>"false"</c>, from localization's area view
    /// (<c>Ai:ModelSelectionEnabled</c>, stored as <c>Areas:Localization:Ai:ModelSelectionEnabled</c>), the value the
    /// Assistant model endpoints read.
    /// </summary>
    public static string? AiModelSelection(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var view = new AreaConfiguration(configuration).For(Areas.Localization);
        return LocalizationAiSettings.Read(view).ModelSelectionEnabled ? "true" : "false";
    }
}
