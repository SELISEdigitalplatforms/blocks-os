using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Integration.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Integration.Transfer;

/// <summary>
/// The project's integration connections (story #258, build order 12). Export only: a connection is made by its setup
/// run, which creates an IAM role and client credential, so a file never makes one. The file carries what a connection
/// is (its name, template, role and state); never its client credential, secret or ids.
/// </summary>
public sealed class IntegrationTransferArea : TransferArea
{
    public const string Name = "integrations";

    public override string Area => Name;

    public override string Format => "blocks.os.integrations";

    public override int FormatVersion => 1;

    public override TransferAreaKind Kind => TransferAreaKind.ExportOnly;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Integrations";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;
}

/// <summary>The item logic of <see cref="IntegrationTransferArea"/>: one connection by its name.</summary>
public sealed class IntegrationTransferItems(IIntegrationRepository connections) : TransferItems
{
    /// <summary>The name the service shows for a connection saved before connections had names.</summary>
    internal const string LegacyName = "Legacy connection";

    public override string Area => IntegrationTransferArea.Name;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = await HereAsync().ConfigureAwait(false);
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item["connectionName"] is JsonValue value && value.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name) ? name.Trim() : null;
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync().ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>Never called: the area has no import.</summary>
    public override Task<string> CreateAsync(JsonObject item, CancellationToken ct) => throw NotImported();

    /// <summary>Never called: the area has no import.</summary>
    public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct) => throw NotImported();

    private static DataTransferException NotImported() =>
        new(DataTransferCodes.HandlerMissing, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest);

    /// <summary>Every connection here (newest first, as the list shows them), as the file carries it.</summary>
    private async Task<List<TransferExisting>> HereAsync() =>
        [.. (await connections.GetConnectionsAsync().ConfigureAwait(false))
            .Where(c => !string.IsNullOrWhiteSpace(c.ItemId))
            .Select(c => new TransferExisting(c.ItemId, NameOf(c), ItemOf(c)))];

    private static string NameOf(IntegrationSetup connection) =>
        string.IsNullOrWhiteSpace(connection.ConnectionName) ? LegacyName : connection.ConnectionName.Trim();

    /// <summary>Name, template, role slug, source, site and state; never the credential, role id, ids, dates or users.</summary>
    internal static JsonObject ItemOf(IntegrationSetup connection)
    {
        var item = new JsonObject
        {
            ["connectionName"] = NameOf(connection),
            ["templateKey"] = connection.TemplateKey,
        };
        Add(item, "templateDisplayName", connection.TemplateDisplayName);
        Add(item, "templateAccessLevel", connection.TemplateAccessLevel);
        Add(item, "roleSlug", connection.RoleSlug);
        Add(item, "source", connection.Source);
        Add(item, "siteUrl", connection.SiteUrl);
        Add(item, "status", connection.Status);
        return item;
    }

    private static void Add(JsonObject item, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) item[field] = value;
    }
}

public static class IntegrationTransferServiceCollectionExtensions
{
    /// <summary>
    /// The integrations transfer area, export only (Api and the os worker part). The connection store is added only when
    /// not there yet: the Api has it from <c>AddConfigurationServices</c>.
    /// </summary>
    public static IServiceCollection AddIntegrationTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IIntegrationRepository, IntegrationRepository>();
        return services.AddNameKeyTransfer<IntegrationTransferArea, IntegrationTransferItems>();
    }
}
