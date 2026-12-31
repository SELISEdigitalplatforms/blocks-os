using System.Text.Json.Nodes;
using Blocks.DataAccess;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Identifier.DomainService.Access.Transfer;

/// <summary>
/// The project's MFA settings in IAM as one item (environment migration): written through IAM's own
/// <c>mfa/config</c>. Roles are named by slug and the mail template by name; both must be here.
/// </summary>
public sealed class MfaTransferArea : TransferArea
{
    public const string Name = "mfa";

    public override string Area => Name;

    public override string Format => "blocks.os.mfa";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Iam";

    public override string JobQueue => IamTransferArea.Queue;
}

/// <summary>The item logic of <see cref="MfaTransferArea"/>: one item, <c>{ kind: "mfa-config" }</c>.</summary>
public sealed class MfaTransferItems(IIamSettingsTransferClient iam, IIamTransferClient roles, IMfaMailTemplates templates) : TransferItems
{
    public const string Key = "mfa-config";
    public const string KindRole = "role";
    public const string KindMailTemplate = "mail template";

    public override string Area => MfaTransferArea.Name;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var here = await HereAsync(ct).ConfigureAwait(false);
        if (ids is null) return [here.Item];
        var missing = ids.Where(id => id != Key).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return ids.Count == 0 ? [] : [here.Item];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Text(item, "kind") == Key ? Key : null;
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct) =>
        keys.Contains(Key, KeyComparer) ? [await HereAsync(ct).ConfigureAwait(false)] : [];

    /// <summary>Each role must be here (by slug) and the mail template (by name).</summary>
    public override async Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        var open = items.Where(r => !r.IsBlocked).ToList();
        if (open.Count == 0) return;
        var slugs = (await roles.GetRolesAsync(ct).ConfigureAwait(false)).Select(r => r.Slug.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var review in open)
        {
            if (Texts(review.Item["mfaRequiredRoles"]).Concat(Texts(review.Item["mfaExemptRoles"])).FirstOrDefault(s => !slugs.Contains(s)) is { } role)
            {
                review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = KindRole, ["name"] = role });
            }
            else if (Text(review.Item, "mfaTemplate") is { } template && await templates.IdAsync(template, ct).ConfigureAwait(false) is null)
            {
                review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = KindMailTemplate, ["name"] = template });
            }
        }
    }

    /// <summary>IAM always has the settings (its defaults when never saved): saving them is the same as an update.</summary>
    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        await SaveAsync(item, ct).ConfigureAwait(false);
        return Key;
    }

    public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct) => SaveAsync(item, ct);

    private async Task SaveAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var body = new JsonObject
        {
            ["enableMfa"] = item["enabled"]?.DeepClone(),
            ["userMfaType"] = item["allowedMethods"]?.DeepClone(),
            ["requireMfaForAllUsers"] = item["requireMfaForAllUsers"]?.DeepClone(),
            ["mfaRequiredRoles"] = Array(Texts(item["mfaRequiredRoles"])),
            ["mfaExemptRoles"] = Array(Texts(item["mfaExemptRoles"])),
            ["allowUserOptOut"] = item["allowUserOptOut"]?.DeepClone(),
            ["allowBackupCodes"] = item["allowBackupCodes"]?.DeepClone(),
            ["backupCodesCount"] = item["backupCodesCount"]?.DeepClone(),
        };

        // Left out, IAM keeps the template it has.
        if (Text(item, "mfaTemplate") is { } name)
        {
            var id = await templates.IdAsync(name, ct).ConfigureAwait(false) ?? throw Missing(KindMailTemplate, name);
            body["mfaTemplate"] = new JsonObject { ["templateName"] = name, ["templateId"] = id };
        }

        var answer = await iam.SaveMfaConfigAsync(body, ct).ConfigureAwait(false);
        if (!answer.IsSuccess && answer.Errors?.TryGetValue(IamTransferClient.MfaRequiredByApiRules, out var count) == true)
        {
            // blocks-iam keeps MFA while API Verification rules need it (spec §6.6): refused with its code and count.
            throw new DataTransferException(
                IamTransferClient.MfaRequiredByApiRules,
                Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict,
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["count"] = count });
        }

        if (!answer.IsSuccess) throw Invalid(answer.Errors?.Keys.FirstOrDefault() is { Length: > 0 } key ? Camel(key) : "enabled");
    }

    /// <summary>The settings here as the file carries them: role slugs sorted, the template by name.</summary>
    private async Task<TransferExisting> HereAsync(CancellationToken ct)
    {
        var config = await iam.GetMfaConfigAsync(ct).ConfigureAwait(false) ?? [];
        var item = new JsonObject
        {
            ["kind"] = Key,
            ["enabled"] = config["enabled"]?.DeepClone() ?? false,
            ["allowedMethods"] = config["allowedMethods"]?.DeepClone() ?? new JsonArray(),
            ["requireMfaForAllUsers"] = config["requireMfaForAllUsers"]?.DeepClone() ?? false,
            ["mfaRequiredRoles"] = Array(Texts(config["mfaRequiredRoles"])),
            ["mfaExemptRoles"] = Array(Texts(config["mfaExemptRoles"])),
            ["allowUserOptOut"] = config["allowUserOptOut"]?.DeepClone() ?? true,
            ["allowBackupCodes"] = config["allowBackupCodes"]?.DeepClone() ?? true,
            ["backupCodesCount"] = config["backupCodesCount"]?.DeepClone() ?? 10,
        };

        // IAM's GET may leave the template out; when it has one, the file names it.
        if (config["mfaTemplate"] is JsonObject template)
        {
            var name = Text(template, "templateId") is { } id ? await templates.NameAsync(id, ct).ConfigureAwait(false) : null;
            name ??= Text(template, "templateName");
            if (name is not null) item["mfaTemplate"] = name;
        }

        return new TransferExisting(Key, Key, item);
    }

    private static JsonArray Array(IEnumerable<string> values) =>
        new([.. values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Select(v => (JsonNode)v)]);

    private static string Camel(string field) => field.Length == 0 ? field : char.ToLowerInvariant(field[0]) + field[1..];

    private static List<string> Texts(JsonNode? node) =>
        [.. (node as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var text) ? text.Trim() : null).OfType<string>().Where(t => t.Length > 0)];

    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}

/// <summary>The Default organization's mail templates, which IAM sends MFA mail with (the console offers only those).</summary>
public interface IMfaMailTemplates
{
    /// <summary>The name of the template with this id; null when there is none.</summary>
    Task<string?> NameAsync(string id, CancellationToken ct);

    /// <summary>The id of the template with this name (of several, the lowest id); null when there is none.</summary>
    Task<string?> IdAsync(string name, CancellationToken ct);
}

/// <summary>
/// Reads the context project's <c>EmailTemplates</c> directly, as <see cref="Migration.MailPreCheck"/> does: Identifier does
/// not reference Configuration.DomainService, whose template service owns the collection.
/// </summary>
public sealed class MfaMailTemplates(IDbContextProvider db, IBlocksDataAccess dataAccess) : IMfaMailTemplates
{
    private static readonly BsonArray _defaultOrganization = ["default", "", BsonNull.Value];

    public async Task<string?> NameAsync(string id, CancellationToken ct)
    {
        var template = await FirstAsync(Builders<BsonDocument>.Filter.Eq("_id", id), "MfaMailTemplates.NameAsync", ct).ConfigureAwait(false);
        return template is not null && template.TryGetValue("Name", out var name) && name.IsString ? name.AsString : null;
    }

    public async Task<string?> IdAsync(string name, CancellationToken ct)
    {
        var template = await FirstAsync(Builders<BsonDocument>.Filter.Eq("Name", name), "MfaMailTemplates.IdAsync", ct).ConfigureAwait(false);
        return template?["_id"].ToString();
    }

    private async Task<BsonDocument?> FirstAsync(FilterDefinition<BsonDocument> filter, string callSite, CancellationToken ct)
    {
        filter &= new BsonDocument("OrganizationId", new BsonDocument("$in", _defaultOrganization));
        var scope = await dataAccess.ReadAsync(OsSchemas.MailTemplate, filter, callSite).ConfigureAwait(false);
        return scope.Granted
            ? await scope.Apply(db.GetCollection<BsonDocument>("EmailTemplates")).Sort(Builders<BsonDocument>.Sort.Ascending("_id")).Limit(1).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
    }
}

public static class MfaTransferServiceCollectionExtensions
{
    /// <summary>The MFA settings transfer area (Api and the os worker part) and its IAM client.</summary>
    public static IServiceCollection AddMfaTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient(IamTransferClient.HttpClientName);
        services.AddHttpContextAccessor();
        services.TryAddScoped<IIamTransferClient, IamTransferDatabase>();
        services.TryAddScoped<IIamSettingsTransferClient, IamTransferClient>();
        services.TryAddScoped<IMfaMailTemplates, MfaMailTemplates>();
        return services.AddNameKeyTransfer<MfaTransferArea, MfaTransferItems>();
    }
}
