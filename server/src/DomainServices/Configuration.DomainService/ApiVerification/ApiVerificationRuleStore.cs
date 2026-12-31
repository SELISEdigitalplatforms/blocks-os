using System.Collections.Concurrent;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using DataGateway.DomainService.Helpers;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Configuration.DomainService.ApiVerification;

/// <summary>
/// The rules of the current environment (collection <see cref="ApiVerificationRule.CollectionName"/> in the
/// environment's own database, taken from the signed-in context only) and their change records.
/// </summary>
public interface IApiVerificationRuleStore
{
    Task<IReadOnlyList<ApiVerificationRule>> ListAsync(CancellationToken cancellationToken);

    Task<ApiVerificationRule?> FindAsync(string apiNameKey, CancellationToken cancellationToken);

    /// <summary>The number of rules that require a captcha.</summary>
    Task<long> CountCaptchaRulesAsync(CancellationToken cancellationToken);

    /// <summary>Creates or replaces the rule of <see cref="ApiVerificationRule.ApiNameKey"/>, keeping its creation stamp.</summary>
    Task SaveAsync(ApiVerificationRule rule, CancellationToken cancellationToken);

    Task DeleteAsync(string apiNameKey, CancellationToken cancellationToken);

    /// <summary>Inserts one change record into <c>ObjectAuditLogs</c> and returns its id.</summary>
    Task<string> AddChangeRecordAsync(BsonDocument record, CancellationToken cancellationToken);

    Task RemoveChangeRecordAsync(string recordId, CancellationToken cancellationToken);
}

public sealed class ApiVerificationRuleStore(IDbContextProvider dbContextProvider) : IApiVerificationRuleStore
{
    public const string UniqueIndexName = "ApiNameKey_unique";

    // One index creation per process and database; a failed attempt is forgotten so that the next write tries again.
    private static readonly ConcurrentDictionary<string, Lazy<Task>> _indexes = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<ApiVerificationRule>> ListAsync(CancellationToken cancellationToken) =>
        await Rules().Find(FilterDefinition<ApiVerificationRule>.Empty).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<ApiVerificationRule?> FindAsync(string apiNameKey, CancellationToken cancellationToken) =>
        await Rules().Find(ByKey(apiNameKey)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public Task<long> CountCaptchaRulesAsync(CancellationToken cancellationToken) =>
        Rules().CountDocumentsAsync(
            Builders<ApiVerificationRule>.Filter.Eq(r => r.RequireCaptcha, true), cancellationToken: cancellationToken);

    public async Task SaveAsync(ApiVerificationRule rule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var collection = Rules();
        await EnsureIndexAsync(collection, cancellationToken).ConfigureAwait(false);

        var update = Builders<ApiVerificationRule>.Update
            .SetOnInsert(r => r.ItemId, Guid.NewGuid().ToString())
            .SetOnInsert(r => r.CreatedDate, rule.LastUpdatedDate)
            .SetOnInsert(r => r.CreatedBy, rule.LastUpdatedBy)
            .Set(r => r.ApiName, rule.ApiName)
            .Set(r => r.Service, rule.Service)
            .Set(r => r.RequireCaptcha, rule.RequireCaptcha)
            .Set(r => r.RequireMfa, rule.RequireMfa)
            .Set(r => r.AllowUserless, rule.AllowUserless)
            .Set(r => r.AllowBackground, rule.AllowBackground)
            .Set(r => r.LastUpdatedDate, rule.LastUpdatedDate)
            .Set(r => r.LastUpdatedBy, rule.LastUpdatedBy);
        var options = new UpdateOptions { IsUpsert = true };
        try
        {
            await collection.UpdateOneAsync(ByKey(rule.ApiNameKey), update, options, cancellationToken).ConfigureAwait(false);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            // Another save created the rule in the same instant: it exists now, so the same update replaces it.
            await collection.UpdateOneAsync(ByKey(rule.ApiNameKey), update, options, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task DeleteAsync(string apiNameKey, CancellationToken cancellationToken) =>
        Rules().DeleteOneAsync(ByKey(apiNameKey), cancellationToken);

    public async Task<string> AddChangeRecordAsync(BsonDocument record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await Records().InsertOneAsync(record, cancellationToken: cancellationToken).ConfigureAwait(false);
        return record["_id"].AsString;
    }

    public Task RemoveChangeRecordAsync(string recordId, CancellationToken cancellationToken) =>
        Records().DeleteOneAsync(new BsonDocument("_id", recordId), cancellationToken);

    private IMongoCollection<ApiVerificationRule> Rules() =>
        dbContextProvider.GetCollection<ApiVerificationRule>(ApiVerificationRule.CollectionName)
            ?? throw new InvalidOperationException("No environment database in the current context.");

    private IMongoCollection<BsonDocument> Records() =>
        dbContextProvider.GetCollection<BsonDocument>(AuditLogDocument.CollectionName)
            ?? throw new InvalidOperationException("No environment database in the current context.");

    private static FilterDefinition<ApiVerificationRule> ByKey(string apiNameKey) =>
        Builders<ApiVerificationRule>.Filter.Eq(r => r.ApiNameKey, apiNameKey);

    private static async Task EnsureIndexAsync(IMongoCollection<ApiVerificationRule> collection, CancellationToken cancellationToken)
    {
        var database = collection.Database.DatabaseNamespace.DatabaseName;
        var lazy = _indexes.GetOrAdd(database, _ => new Lazy<Task>(() => CreateIndexAsync(collection)));
        try
        {
            await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _indexes.TryRemove(new KeyValuePair<string, Lazy<Task>>(database, lazy));
            throw;
        }
    }

    // Not tied to one request's cancellation: other requests may wait on the same creation.
    private static Task CreateIndexAsync(IMongoCollection<ApiVerificationRule> collection) =>
        collection.Indexes.CreateOneAsync(
            new CreateIndexModel<ApiVerificationRule>(
                Builders<ApiVerificationRule>.IndexKeys.Ascending(r => r.ApiNameKey),
                new CreateIndexOptions { Name = UniqueIndexName, Unique = true }));

    /// <summary>For tests: forgets which databases already have the index.</summary>
    internal static void ResetIndexCache() => _indexes.Clear();
}
