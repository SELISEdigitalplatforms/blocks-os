namespace Localization.DomainService.Services
{
    /// <summary>Resolves the Blocks Agents model a project's localization AI calls use.</summary>
    public interface ITranslationModelResolver
    {
        /// <summary>
        /// The model for <paramref name="projectId"/> (empty allowed), or the cause it could not be resolved. Never throws:
        /// every failure, a timeout included, is a result. A result is reused for 5 minutes in this process.
        /// </summary>
        Task<TranslationModelResolution> ResolveAsync(string projectId);
    }
}
