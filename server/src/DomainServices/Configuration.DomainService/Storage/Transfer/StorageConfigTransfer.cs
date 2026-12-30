using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Migration;
using Blocks.Extension.DependencyInjection;
using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Shared.Secrets;
using Configuration.DomainService.Storage.Repositories;
using Configuration.DomainService.Storage.RequestModel;
using Configuration.DomainService.Storage.Services;
using Configuration.DomainService.Storage.Validators;
using DomainService.Configuration;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Storage.Transfer;

/// <summary>
/// The project's storage configurations (story #258, build order 9). Found by name (exact, as the service keeps it), in
/// any project; ticked rows are created or updated. Credentials are never exported: a new configuration needs the ones
/// of its provider typed in the review (the service refuses it otherwise). An update changes only the URL expiry, size
/// and upload-completion settings, as the service allows, and keeps the credentials here; a file that changes the
/// provider or its address is blocked. The <c>Default</c> configuration (copied to every project) is built in.
/// </summary>
public sealed class StorageConfigTransferArea : TransferArea
{
    public const string Name = "storage-config";

    public const string ConnectionString = "connectionString";
    public const string SecretKey = "secretKey";
    public const string AccessKey = "accessKey";
    public const string Password = "password";

    public override string Area => Name;

    public override string Format => "blocks.os.storage-config";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Storage";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;

    public override IReadOnlyCollection<string> SecretFields => [ConnectionString, SecretKey, AccessKey, Password];
}

/// <summary>The item logic of <see cref="StorageConfigTransferArea"/>: one configuration without its credentials.</summary>
public sealed class StorageConfigTransferItems(IStorageConfigurationService storage) : TransferItems
{
    /// <summary>The configuration every project gets from the seed; never exported or imported.</summary>
    public const string DefaultName = "Default";

    /// <summary>Fixed once a configuration exists: the service never changes them on an update.</summary>
    private static readonly string[] FixedFields = ["storageStrategy", "cloudStorageRegionEndPoint", "host", "port", "userName", "remoteBasePath"];

    public override string Area => StorageConfigTransferArea.Name;

    public override StringComparer KeyComparer => StringComparer.Ordinal;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = (await HereAsync().ConfigureAwait(false)).Where(e => !e.BuiltIn).ToList();
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Text(item, "name")?.Trim();
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync().ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>
    /// A new row asks only for the credentials of its provider; an update asks for none (they are kept) and is blocked
    /// when it would change the provider or its address.
    /// </summary>
    public override Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        foreach (var review in items.Where(r => !r.IsBlocked))
        {
            var wanted = review.Existing is null ? SecretsOf(Text(review.Item, "storageStrategy")) : [];
            foreach (var field in review.Fields.Where(f => !wanted.Contains(f.Field)).ToList())
            {
                review.Fields.Remove(field);
            }

            if (review.Existing is { } existing
                && FixedFields.Any(f => !string.Equals(Text(existing.Item, f), Text(review.Item, f), StringComparison.Ordinal)))
            {
                review.Block(DataTransferCodes.UpdateNotAllowed);
            }
        }

        return Task.CompletedTask;
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var request = RequestOf(item);
        request.Name = KeyOf(item);
        request.StorageStrategy = Text(item, "storageStrategy");
        request.CloudStorageRegionEndPoint = Text(item, "cloudStorageRegionEndPoint");
        request.Host = Text(item, "host");
        request.Port = Text(item, "port");
        request.UserName = Text(item, "userName");
        request.RemoteBasePath = Text(item, "remoteBasePath");
        request.ConnectionString = Text(item, StorageConfigTransferArea.ConnectionString);
        request.SecretKey = Text(item, StorageConfigTransferArea.SecretKey);
        request.AccessKey = Text(item, StorageConfigTransferArea.AccessKey);
        request.Password = Text(item, StorageConfigTransferArea.Password);
        return Saved(await storage.SaveAsync(request).ConfigureAwait(false)) ?? string.Empty;
    }

    /// <summary>Only the settings an update may change; the credentials and the provider stay as they are here.</summary>
    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        var request = RequestOf(item);
        request.UpdateRequest = true;
        request.ItemId = existing.Id;
        Saved(await storage.SaveAsync(request).ConfigureAwait(false));
    }

    /// <summary>The credentials a new configuration of this provider needs, as the service checks them.</summary>
    internal static IReadOnlyCollection<string> SecretsOf(string? strategy) => strategy switch
    {
        "Azure" => [StorageConfigTransferArea.ConnectionString],
        "AWS" or "S3Compatible" => [StorageConfigTransferArea.AccessKey, StorageConfigTransferArea.SecretKey],
        "SftpStorage" => [StorageConfigTransferArea.Password],
        _ => [],
    };

    /// <summary>The settings both a create and an update carry.</summary>
    private static SaveStorageConfigurationRequest RequestOf(JsonObject item) => new()
    {
        UploadUrlExpirySeconds = Number(item, "uploadUrlExpirySeconds") is { } upload ? (int)upload : null,
        DownloadUrlExpirySeconds = Number(item, "downloadUrlExpirySeconds") is { } download ? (int)download : null,
        MaxFileSizeInBytes = Number(item, "maxFileSizeInBytes"),
        HostKeyFingerprint = Text(item, "hostKeyFingerprint"),
        UploadCompletionRequiredFor = item["uploadCompletionRequiredFor"] is JsonArray list
            ? [.. list.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var t) ? t : null).OfType<string>()]
            : null,
    };

    /// <summary>The saved id; a refused save names its first field (camelCase, as in the file).</summary>
    private static string? Saved(BaseMutationResponse answer)
    {
        if (answer.IsSuccess) return answer.ItemId;
        var field = answer.Errors is { Count: > 0 } errors ? errors.First().Key : "name";
        throw Invalid(field.Length == 0 ? "name" : char.ToLowerInvariant(field[0]) + field[1..]);
    }

    /// <summary>Every configuration here, as the file carries it; <c>Default</c> is built in.</summary>
    private async Task<List<TransferExisting>> HereAsync() =>
        [.. (await storage.GetAllAsync().ConfigureAwait(false))
            .Where(c => !string.IsNullOrWhiteSpace(c.ItemId) && !string.IsNullOrWhiteSpace(c.Name))
            .Select(c => new TransferExisting(c.ItemId, c.Name.Trim(), ItemOf(c), BuiltIn: string.Equals(c.Name.Trim(), DefaultName, StringComparison.Ordinal)))];

    /// <summary>Name, provider, address and upload settings; never a credential or its status. Empty values are left out.</summary>
    internal static JsonObject ItemOf(StorageConfigurationResponse c)
    {
        var item = new JsonObject { ["name"] = c.Name.Trim() };
        void Put(string field, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) item[field] = value;
        }

        Put("storageStrategy", c.StorageStrategy);
        Put("cloudStorageRegionEndPoint", c.CloudStorageRegionEndPoint);
        Put("host", c.Host);
        Put("port", c.Port);
        Put("userName", c.UserName);
        Put("remoteBasePath", c.RemoteBasePath);
        Put("hostKeyFingerprint", c.HostKeyFingerprint);
        if (c.UploadUrlExpirySeconds is { } upload) item["uploadUrlExpirySeconds"] = upload;
        if (c.DownloadUrlExpirySeconds is { } download) item["downloadUrlExpirySeconds"] = download;
        if (c.MaxFileSizeInBytes is { } size) item["maxFileSizeInBytes"] = size;
        if (c.UploadCompletionRequiredFor is { Count: > 0 } modifiers)
        {
            item["uploadCompletionRequiredFor"] = new JsonArray([.. modifiers.Select(m => (JsonNode)m)]);
        }

        return item;
    }

    private static long? Number(JsonObject item, string field) =>
        item[field] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number
            && long.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    /// <summary>Text as the file has it; null when blank.</summary>
    internal static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

/// <summary>
/// Reads each exported configuration's credentials in the source for "Copy secrets", as the caller: only the ones its
/// provider needs to be created. An old configuration not migrated yet holds them itself. A new configuration needs
/// them when its provider has any (the service refuses it otherwise).
/// </summary>
public sealed class StorageConfigSecretReader(IStorageConfigurationRepository repository, ISecretService secrets) : ITransferSecretReader
{
    private static readonly Dictionary<string, StorageSecretField> _fields = new(StringComparer.Ordinal)
    {
        [StorageConfigTransferArea.ConnectionString] = StorageSecretFields.ConnectionString,
        [StorageConfigTransferArea.SecretKey] = StorageSecretFields.SecretKey,
        [StorageConfigTransferArea.AccessKey] = StorageSecretFields.AccessKey,
        [StorageConfigTransferArea.Password] = StorageSecretFields.Password,
    };

    public string Area => StorageConfigTransferArea.Name;

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadAsync(IReadOnlyList<JsonObject> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = new List<IReadOnlyDictionary<string, string>>(items.Count);
        foreach (var item in items)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var name = StorageConfigTransferItems.Text(item, "name")?.Trim();
            var stored = name is null ? null : await repository.GetByNameAsync(name).ConfigureAwait(false);
            if (stored is not null)
            {
                foreach (var path in StorageConfigTransferItems.SecretsOf(stored.Settings.StorageStrategy))
                {
                    var field = _fields[path];
                    var value = stored.LegacySecrets is { } legacy
                        ? field.GetValue(legacy)
                        : await TransferSecretValue.ReadAsync(secrets, field.GetSecretId(stored.Settings), ct).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(value)) values[path] = value;
                }
            }

            result.Add(values);
        }

        return result;
    }

    public bool NeedsSecretToCreate(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return StorageConfigTransferItems.SecretsOf(StorageConfigTransferItems.Text(item, "storageStrategy")).Count > 0;
    }
}

public static class StorageConfigTransferServiceCollectionExtensions
{
    /// <summary>
    /// The storage configuration transfer area and its secret reader (Api and the os worker part). The storage
    /// configuration service and what it needs are added only when not there yet: the Api has them from
    /// <c>AddConfigurationServices</c>.
    /// </summary>
    public static IServiceCollection AddStorageConfigTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBlocksStorageConfiguration();
        services.TryAddSingleton<IStorageConfigurationRepository, StorageConfigurationRepository>();
        services.TryAddSingleton<IValidator<SaveStorageConfigurationRequest>, StorageConfigurationValidator>();
        services.TryAddSingleton<IStorageConfigurationService, StorageConfigurationService>();
        services.AddTransferSecretReader<StorageConfigSecretReader>();
        return services.AddNameKeyTransfer<StorageConfigTransferArea, StorageConfigTransferItems>();
    }
}
