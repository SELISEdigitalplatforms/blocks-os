using Blocks.Genesis;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories.LocalizationAi
{
    /// <summary>
    /// <see cref="ILocalizationAiSettingsRepository"/> over the project's database. As the model catalogue, it takes the
    /// database provider from the container on first use, so a host without one still builds the assistant.
    /// </summary>
    public sealed class LocalizationAiSettingsRepository : ILocalizationAiSettingsRepository
    {
        private static readonly FilterDefinition<LocalizationAiProjectSettings> _byId =
            Builders<LocalizationAiProjectSettings>.Filter.Eq(s => s.Id, LocalizationAiProjectSettings.DefaultId);

        private readonly IServiceProvider _services;

        public LocalizationAiSettingsRepository(IServiceProvider services)
        {
            _services = services;
        }

        private IMongoCollection<LocalizationAiProjectSettings> Collection(string projectId) =>
            _services.GetRequiredService<IDbContextProvider>().GetDatabase(projectId)
                .GetCollection<LocalizationAiProjectSettings>(LocalizationAiProjectSettings.CollectionName);

        public async Task<LocalizationAiProjectSettings?> FindAsync(string projectId, CancellationToken cancellationToken)
        {
            return await Collection(projectId).Find(_byId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task SaveAsync(string projectId, string? modelId, string? updatedBy, DateTime updatedDate, CancellationToken cancellationToken)
        {
            var collection = Collection(projectId);
            var update = Builders<LocalizationAiProjectSettings>.Update
                .Set(s => s.ModelId, modelId)
                .Set(s => s.IsSystemModel, true)
                .Set(s => s.UpdatedBy, updatedBy)
                .Set(s => s.UpdatedDate, updatedDate);
            try
            {
                await collection.UpdateOneAsync(_byId, update, new UpdateOptions { IsUpsert = true }, cancellationToken).ConfigureAwait(false);
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                // A concurrent upsert created the document first; it exists now, so a plain update applies.
                await collection.UpdateOneAsync(_byId, update, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
