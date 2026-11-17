using Blocks.Genesis;
using Identifier.DomainService.ManagedService;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Entities;
using Mail.DomainService.Shared.Utilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Api.Composition.Logic;

/// <summary>
/// Logic's read of <c>Service/GetAll</c>, as it was before Phase 5. The rows come from the caller's tenant database while it
/// still has <c>BlocksManagedServices</c> (an impersonating caller, or a tenant without the collection, reads root). A
/// referenced secret is read in the row's own tenant context (the caller's tenant when the row has none), as
/// <see cref="TenantSecretReader"/> does; a legacy cipher text goes through the salt ladder (the caller's salt, the context
/// tenant's, the root tenant's, then the fallback key).
/// </summary>
public sealed class LogicServiceReader
{
    private const string Collection = "BlocksManagedServices";
    private const string FallbackEncryptionKey = "LMT";

    private readonly IDbContextProvider _dbContextProvider;
    private readonly IBlocksSecret _blocksSecret;
    private readonly ITenants _tenants;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LogicServiceReader> _logger;
    private readonly IServiceScopeFactory _scopes;

    public LogicServiceReader(
        IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret, ITenants tenants, IConfiguration configuration,
        ILogger<LogicServiceReader> logger, IServiceScopeFactory scopes)
    {
        _dbContextProvider = dbContextProvider;
        _blocksSecret = blocksSecret;
        _tenants = tenants;
        _configuration = configuration;
        _logger = logger;
        _scopes = scopes;
    }

    private IMongoDatabase RootDb() =>
        _dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName);

    private async Task<IMongoDatabase> ResolvedDbAsync()
    {
        var context = BlocksContext.GetContext() ?? throw new InvalidOperationException("Tenant context is required.");
        if (context.Impersonated)
        {
            return RootDb();
        }

        var tenantDb = _dbContextProvider.GetDatabase(context.TenantId);
        using var names = await tenantDb.ListCollectionNamesAsync(new ListCollectionNamesOptions
        {
            Filter = new BsonDocument("name", Collection)
        });
        return await names.AnyAsync() ? tenantDb : RootDb();
    }

    public async Task<GetAllServiceResponse> GetAllAsync(GetAllServiceRequest request)
    {
        var collection = (await ResolvedDbAsync()).GetCollection<BlocksManagedService>(Collection);
        var filter = Builders<BlocksManagedService>.Filter.Eq(s => s.TenantId, BlocksContext.GetContext()?.TenantId ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(request?.Filter?.ServiceName))
        {
            filter &= Builders<BlocksManagedService>.Filter.Eq(s => s.Name, request.Filter?.ServiceName);
        }

        if (!string.IsNullOrWhiteSpace(request?.Filter?.ServiceId))
        {
            filter &= Builders<BlocksManagedService>.Filter.Eq(s => s.ServiceId, request.Filter?.ServiceId);
        }

        var rows = await collection.Find(filter).Limit(request!.PageSize).Skip(request.PageSize * request.Page).ToListAsync();
        var count = await collection.CountDocumentsAsync(filter);

        var tenantId = ResolveEncryptionTenantId();
        var tenant = _tenants.GetTenantByID(tenantId);
        if (tenant is null && rows.Count > 0)
        {
            _logger.LogWarning("Tenant {TenantId} did not resolve; decrypting {Count} service(s) with the fallback key", tenantId, rows.Count);
        }

        var contextTenantId = BlocksContext.GetContext()?.TenantId;
        var firstSalt = tenant?.TenantSalt ?? FallbackEncryptionKey;
        var extraSalts = ExtraSalts(firstSalt, contextTenantId);
        var keySource = tenant is null ? "fallback" : "tenant salt";

        foreach (var item in rows)
        {
            item.ServiceType ??= "backend";
            item.ServiceBusConnectionString = string.IsNullOrEmpty(item.ServiceBusConnectionStringReference)
                ? DecryptLegacy(item, firstSalt, extraSalts, tenantId, keySource)
                : await ReadReferencedAsync(item, contextTenantId);
            item.ServiceBusConnectionStringReference = null;
        }

        return new GetAllServiceResponse { Data = rows.AsQueryable(), TotalCount = count };
    }

    private List<string> ExtraSalts(string firstSalt, string? contextTenantId)
    {
        var salts = new List<string>();
        if (!string.IsNullOrEmpty(contextTenantId))
        {
            salts.Add(_tenants.GetTenantByID(contextTenantId)?.TenantSalt ?? string.Empty);
        }

        var rootTenantId = _configuration["RootTenantId"];
        if (!string.IsNullOrEmpty(rootTenantId))
        {
            salts.Add(_tenants.GetTenantByID(rootTenantId)?.TenantSalt ?? string.Empty);
        }

        return salts.Where(x => !string.IsNullOrEmpty(x) && x != firstSalt).Distinct().ToList();
    }

    private string DecryptLegacy(BlocksManagedService item, string firstSalt, List<string> extraSalts, string tenantId, string keySource)
    {
        var cipher = item.ServiceBusConnectionString;
        var plain = Decrypt(cipher, firstSalt);
        if (plain.Length > 0 || string.IsNullOrEmpty(cipher))
        {
            return plain;
        }

        foreach (var salt in extraSalts)
        {
            plain = Decrypt(cipher, salt);
            if (plain.Length > 0)
            {
                return plain;
            }
        }

        _logger.LogError(
            "Connection string for service {ServiceId} (tenant {TenantId}) could not be decrypted with the {KeySource} key; returning it empty",
            item.ServiceId, tenantId, keySource);
        return plain;
    }

    /// <summary>The row's tenant (the context tenant when the row has none) is the context of the read.</summary>
    internal async Task<string> ReadReferencedAsync(BlocksManagedService item, string? contextTenantId)
    {
        var secretTenantId = string.IsNullOrEmpty(item.TenantId) ? contextTenantId : item.TenantId;
        string failureType;
        if (string.IsNullOrWhiteSpace(secretTenantId))
        {
            failureType = nameof(InvalidOperationException);
        }
        else
        {
            try
            {
                return await TenantSecretReader.ReadAsync(_scopes, secretTenantId, item.ServiceBusConnectionStringReference!);
            }
            catch (Exception ex)
            {
                // Only the type name leaves the catch: the message carries the reference id.
                failureType = ex.GetType().Name;
            }
        }

        _logger.LogError(
            "Connection string for service {ServiceId} could not be read from Blocks Secrets ({ExceptionType}); returning it empty",
            item.ServiceId, failureType);
        return string.Empty;
    }

    private static string ResolveEncryptionTenantId()
    {
        var context = BlocksContext.GetContext();
        if (context is null)
        {
            return string.Empty;
        }

        return context.Impersonated && !string.IsNullOrEmpty(context.OriginalTenantId) ? context.OriginalTenantId : context.TenantId;
    }

    private static string Decrypt(string cipher, string salt)
    {
        if (EncryptionHelper.TryDecrypt(cipher, salt, out var plain))
        {
            return plain;
        }

        if (salt != FallbackEncryptionKey && EncryptionHelper.TryDecrypt(cipher, FallbackEncryptionKey, out plain))
        {
            return plain;
        }

        return string.Empty;
    }
}
