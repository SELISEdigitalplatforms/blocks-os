namespace Localization.DomainService.Services
{
    /// <summary>
    /// The project's localization AI model setting behind the Assistant endpoints (spec #375 §6.3). Every read and write
    /// is for the caller's project (<c>BlocksContext</c> tenant) only; no project id is taken from a request.
    /// </summary>
    public interface ILocalizationAiSettingsService
    {
        /// <summary><c>Ai:ModelSelectionEnabled</c> of localization's configuration, read on every call.</summary>
        bool SelectionEnabled { get; }

        /// <summary>
        /// The allowed models that exist in the catalogue, in <c>AllowedModelIds</c> order, with their display names. Empty,
        /// without a read, when the catalogue tenant or the allowed list is empty. A catalogue failure is thrown.
        /// </summary>
        Task<IReadOnlyList<LocalizationAiModel>> GetModelsAsync(CancellationToken cancellationToken);

        /// <summary>The caller's project setting, or the default state when none is saved. A database failure is thrown.</summary>
        Task<LocalizationAiProjectSettingsView> GetSettingsAsync(CancellationToken cancellationToken);

        /// <summary>Null or blank (use the default), or a trimmed id in <c>AllowedModelIds</c>.</summary>
        bool CanSave(string? modelId);

        /// <summary>
        /// Saves <paramref name="modelId"/> (trimmed, or null for blank) for the caller's project and drops the project's
        /// cached model in this process. The caller checks <see cref="CanSave"/> first.
        /// </summary>
        Task SaveAsync(string? modelId, CancellationToken cancellationToken);
    }

    /// <summary>One model of <c>GET Models</c>: never an endpoint, key, provider URL or API version.</summary>
    public sealed record LocalizationAiModel(string Id, string Name, bool IsDefault);

    /// <summary>The body of <c>GET Settings</c>.</summary>
    public sealed record LocalizationAiProjectSettingsView(
        string? ModelId, bool IsAllowed, string? DefaultModelId, string? UpdatedBy, DateTime? UpdatedDate);
}
