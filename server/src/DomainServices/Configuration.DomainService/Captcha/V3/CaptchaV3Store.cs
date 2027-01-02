using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Configuration.DomainService.Captcha.V3;

/// <summary>
/// The reCAPTCHA v3 rows of the environment of the signed-in context (spec §6.1): key <c>captcha-v3</c> in
/// <c>KeyValueStores</c> of the environment's own database. Only this key is ever read or written here.
/// </summary>
public interface ICaptchaV3Store
{
    /// <summary>
    /// Every row under the key, read raw so that a damaged row (also one whose value is null) is seen, ordered by
    /// <c>ItemId</c> (ordinal). One database read. A failed read throws; it never answers "no settings".
    /// </summary>
    Task<CaptchaV3Rows> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Adds the first row; answers its <c>ItemId</c>.</summary>
    Task<string> AddAsync(CaptchaV3Record record, CancellationToken cancellationToken);

    /// <summary>Replaces the value of the row <paramref name="itemId"/>; false when that row no longer exists.</summary>
    Task<bool> UpdateAsync(string itemId, CaptchaV3Record record, CancellationToken cancellationToken);

    /// <summary>Removes every row under the key.</summary>
    Task DeleteAllAsync(CancellationToken cancellationToken);
}

public sealed class CaptchaV3Store(IKeyValueStore store, IDbContextProvider dbContextProvider) : ICaptchaV3Store
{
    /// <summary>The key of the v3 settings, the same as in Genesis.</summary>
    public const string StoreKey = "captcha-v3";

    /// <summary>The key/value collection of Genesis's <see cref="MongoKeyValueStore"/>.</summary>
    public const string CollectionName = "KeyValueStores";

    public async Task<CaptchaV3Rows> ReadAsync(CancellationToken cancellationToken)
    {
        // Read directly, not through IKeyValueStore: GetAllAsync leaves out a row whose value is null and fails on one
        // whose fields have the wrong type, and both must count as damaged.
        var collection = dbContextProvider.GetCollection<BsonDocument>(CollectionName)
            ?? throw new InvalidOperationException("No environment database in the current context.");
        var documents = await collection
            .Find(new BsonDocument("Key", StoreKey))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return new CaptchaV3Rows([.. documents.Select(CaptchaV3Settings.Of).OrderBy(r => r.ItemId, StringComparer.Ordinal)]);
    }

    public Task<string> AddAsync(CaptchaV3Record record, CancellationToken cancellationToken) =>
        store.AddAsync(StoreKey, record, tags: null, impersonated: true, cancellationToken: cancellationToken);

    public Task<bool> UpdateAsync(string itemId, CaptchaV3Record record, CancellationToken cancellationToken) =>
        store.UpdateByIdAsync(itemId, record, true, cancellationToken);

    public Task DeleteAllAsync(CancellationToken cancellationToken) =>
        store.DeleteAllAsync(StoreKey, true, cancellationToken);
}
