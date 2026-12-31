using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Microsoft.Extensions.Logging;
using MongoDB.Bson.Serialization.Attributes;

namespace Configuration.DomainService.ApiVerification;

/// <summary>One API that can be protected, after the reading rules of spec §6.2.</summary>
public sealed record ApiVerificationCatalogEntry(string Name, string Service, bool SupportsCaptcha, bool SupportsMfa, bool IsPublic)
{
    public string Key => ApiVerificationRule.KeyOf(Name);
}

/// <summary>The stored form of the root key <c>api-verification-apis</c>: <c>{ "apis": [ ... ] }</c>.</summary>
[BsonIgnoreExtraElements]
public sealed class ApiVerificationCatalogDocument
{
    [BsonElement("apis")]
    [BsonIgnoreIfNull]
    public List<ApiVerificationCatalogDocumentEntry>? Apis { get; set; }
}

[BsonIgnoreExtraElements]
public sealed class ApiVerificationCatalogDocumentEntry
{
    [BsonElement("name")]
    [BsonIgnoreIfNull]
    public string? Name { get; set; }

    [BsonElement("service")]
    [BsonIgnoreIfNull]
    public string? Service { get; set; }

    [BsonElement("supportsCaptcha")]
    [BsonIgnoreIfNull]
    public bool? SupportsCaptcha { get; set; }

    [BsonElement("supportsMfa")]
    [BsonIgnoreIfNull]
    public bool? SupportsMfa { get; set; }

    [BsonElement("isPublic")]
    [BsonIgnoreIfNull]
    public bool? IsPublic { get; set; }
}

public interface IApiVerificationCatalog
{
    /// <summary>
    /// The APIs that can be protected. Empty when the key is missing; a failed read throws and is never an empty list.
    /// </summary>
    Task<IReadOnlyList<ApiVerificationCatalogEntry>> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reads the catalog from the root key-value store (<c>impersonated: false</c>, as the <c>actions</c> catalog is read).
/// blocks-os never writes it: a person adds it in the rollout.
/// </summary>
public sealed partial class ApiVerificationCatalog(IKeyValueStore store, ILogger<ApiVerificationCatalog> logger) : IApiVerificationCatalog
{
    public const string Key = "api-verification-apis";

    public async Task<IReadOnlyList<ApiVerificationCatalogEntry>> GetAsync(CancellationToken cancellationToken)
    {
        var document = await store.GetAsync<ApiVerificationCatalogDocument>(Key, impersonated: false, cancellationToken).ConfigureAwait(false);
        return Normalize(document?.Apis, logger);
    }

    /// <summary>Leaves out unusable entries and later duplicates (ignoring case), with a warning for each.</summary>
    internal static IReadOnlyList<ApiVerificationCatalogEntry> Normalize(IEnumerable<ApiVerificationCatalogDocumentEntry?>? apis, ILogger logger)
    {
        var result = new List<ApiVerificationCatalogEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var position = -1;
        foreach (var api in apis ?? [])
        {
            position++;
            var name = api?.Name?.Trim();
            var service = api?.Service?.Trim();
            var isPublic = api?.IsPublic == true;
            var captcha = api?.SupportsCaptcha == true;
            // A public API is called without a signed-in user, so it can never pass MFA.
            var mfa = api?.SupportsMfa == true && !isPublic;
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(service) || (!captcha && !mfa))
            {
                LogEntrySkipped(logger, position, name ?? string.Empty);
                continue;
            }

            if (!seen.Add(ApiVerificationRule.KeyOf(name)))
            {
                LogDuplicate(logger, position, name);
                continue;
            }

            result.Add(new ApiVerificationCatalogEntry(name, service, captcha, mfa, isPublic));
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "API verification catalog entry {Position} ('{ApiName}') has no name, no service or no check and is left out.")]
    private static partial void LogEntrySkipped(ILogger logger, int position, string apiName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "API verification catalog entry {Position} repeats the API name '{ApiName}'; the first entry counts.")]
    private static partial void LogDuplicate(ILogger logger, int position, string apiName);
}
