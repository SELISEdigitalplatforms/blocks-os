using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis.Entities.Data;
using Configuration.DomainService.DataGateway.RequestModel;
using Configuration.DomainService.DataGateway.ResponseModel;
using Configuration.DomainService.DataGateway.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.DataGateway.Transfer;

/// <summary>
/// The project's platform data access (story #258, build order 10): the access levels of each platform schema and its
/// policies, in one file (<c>{ kind: "schema" | "policy", ... }</c>). Schemas are found by name and only updated (a
/// platform schema is never created); policies are found by schema and policy name, in any project, and created or
/// updated. Nothing is deleted. Policies are written before the schemas, so the file's access levels win.
/// </summary>
public sealed class PlatformDataAccessTransferArea : TransferArea
{
    public const string Name = "platform-data-access";

    public override string Area => Name;

    public override string Format => "blocks.os.platform-data-access";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "PlatformDataAccess";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;
}

/// <summary>The item logic of <see cref="PlatformDataAccessTransferArea"/>, through <see cref="IPlatformDataAccessService"/>.</summary>
public sealed class PlatformDataAccessTransferItems(IPlatformDataAccessService service) : TransferItems
{
    public const string KindSchema = "schema";
    public const string KindPolicy = "policy";

    /// <summary>The access levels a schema item carries, by the operation the service sets them with.</summary>
    private static readonly (string Field, PolicyOperation Operation)[] _levels =
    [
        ("readAccessLevel", PolicyOperation.READ),
        ("writeAccessLevel", PolicyOperation.WRITE),
        ("editAccessLevel", PolicyOperation.EDIT),
        ("deleteAccessLevel", PolicyOperation.DELETE),
    ];

    /// <summary>How the service's answers are read and the file's rules are written back: camelCase, enums by name.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The platform schemas here by name (read with the items): a policy is saved on the schema of its name.</summary>
    private readonly Dictionary<string, string> _schemaIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The schemas here by name as their items (read with the items): the access levels to keep when a policy is saved.</summary>
    private readonly Dictionary<string, JsonObject> _schemaItems = new(StringComparer.OrdinalIgnoreCase);

    public override string Area => PlatformDataAccessTransferArea.Name;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = await HereAsync(ct).ConfigureAwait(false);
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.GroupBy(e => e.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var schema = Text(item, "schemaName")?.Trim();
        if (schema is null) return null;
        return Kind(item) switch
        {
            KindSchema => KeyOfSchema(schema),
            KindPolicy when Text(item, "policyName")?.Trim() is { } policy => KeyOfPolicy(schema, policy),
            _ => null,
        };
    }

    public override string? NameOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Kind(item) == KindPolicy ? $"{Text(item, "schemaName")} / {Text(item, "policyName")}" : Text(item, "schemaName");
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync(ct).ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>
    /// A schema must be here (a platform schema is never created); a policy's schema must be here too. Access levels
    /// and the policy's operation and type must be ones the service knows.
    /// </summary>
    public override async Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        if (_schemaIds.Count == 0) await HereAsync(ct).ConfigureAwait(false);
        foreach (var review in items.Where(r => !r.IsBlocked))
        {
            var schema = Text(review.Item, "schemaName")!.Trim();
            if (Kind(review.Item) == KindSchema)
            {
                if (review.Existing is null) review.Block(DataTransferCodes.NotFoundHere);
                else if (_levels.FirstOrDefault(l => Level(review.Item, l.Field) is null).Field is { } field)
                {
                    review.Block(DataTransferCodes.ValidationFailed, new Dictionary<string, JsonNode?> { ["field"] = field });
                }

                continue;
            }

            if (!_schemaIds.ContainsKey(schema))
            {
                review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = KindSchema, ["name"] = schema });
            }
            else if (Enum<PolicyOperation>(review.Item, "operation") is null)
            {
                review.Block(DataTransferCodes.ValidationFailed, new Dictionary<string, JsonNode?> { ["field"] = "operation" });
            }
        }
    }

    /// <summary>Policies first, then the schemas' access levels (a saved policy's level is set back, so the file's levels win).</summary>
    public override int OrderOf(JsonObject item) => Kind(item) == KindPolicy ? 0 : 1;

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Kind(item) != KindPolicy) throw new DataTransferException(DataTransferCodes.NotFoundHere, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest);
        return await SavePolicyAsync(item, null, ct).ConfigureAwait(false);
    }

    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        if (Kind(item) == KindPolicy)
        {
            await SavePolicyAsync(item, existing.Id, ct).ConfigureAwait(false);
            return;
        }

        foreach (var (field, operation) in _levels)
        {
            var level = Level(item, field) ?? throw Invalid(field);
            if (Level(existing.Item, field) == level) continue;
            var answer = await service.ConfigureAsync(new ConfigurePlatformAccessRequest
            {
                SchemaId = existing.Id,
                Operation = operation,
                PolicyType = PolicyType.RLS,
                AccessLevel = level,
            }, ct).ConfigureAwait(false);
            Ok(answer, field);
        }
    }

    /// <summary>
    /// Saving a row policy sets its operation's access level to Custom. A policy row is not the schema's level: the level
    /// here is set back, so only a ticked schema row changes levels.
    /// </summary>
    private async Task KeepLevelAsync(string schema, string schemaId, JsonObject policy, CancellationToken ct)
    {
        if ((Enum<PolicyType>(policy, "policyType") ?? default) != PolicyType.RLS) return;
        if (Enum<PolicyOperation>(policy, "operation") is not { } operation) return;
        if (!_schemaItems.TryGetValue(schema, out var here)) return;
        var field = _levels.FirstOrDefault(l => l.Operation == operation).Field;
        if (field is null || Level(here, field) is not { } level || level == SchemaAccessLevel.Custom) return;

        var answer = await service.ConfigureAsync(new ConfigurePlatformAccessRequest
        {
            SchemaId = schemaId,
            Operation = operation,
            PolicyType = PolicyType.RLS,
            AccessLevel = level,
        }, ct).ConfigureAwait(false);
        Ok(answer, field);
    }

    private async Task<string> SavePolicyAsync(JsonObject item, string? itemId, CancellationToken ct)
    {
        if (_schemaIds.Count == 0) await HereAsync(ct).ConfigureAwait(false);
        var schema = Text(item, "schemaName")!.Trim();
        if (!_schemaIds.TryGetValue(schema, out var schemaId)) throw Missing(KindSchema, schema);

        PolicyRuleGroup ruleGroup;
        try
        {
            ruleGroup = item["ruleGroup"] is JsonObject group ? group.Deserialize<PolicyRuleGroup>(Json) ?? new() : new();
        }
        catch (JsonException)
        {
            throw Invalid("ruleGroup");
        }

        var answer = await service.SavePolicyAsync(new SavePlatformPolicyRequest
        {
            ItemId = itemId,
            SchemaId = schemaId,
            PolicyName = Text(item, "policyName")!.Trim(),
            PolicyDescription = Text(item, "description"),
            Operation = Enum<PolicyOperation>(item, "operation"),
            PolicyType = Enum<PolicyType>(item, "policyType"),
            FieldNames = [.. Texts(item["fieldNames"])],
            RuleGroup = ruleGroup,
            Priority = item["priority"] is JsonValue p && p.TryGetValue<int>(out var priority) ? priority : null,
            IsAllowPolicy = item["isAllowPolicy"] is JsonValue a && a.TryGetValue<bool>(out var allow) ? allow : null,
        }, itemId, ct).ConfigureAwait(false);
        var saved = Ok(answer, "policyName");
        await KeepLevelAsync(schema, schemaId, item, ct).ConfigureAwait(false);
        return saved?["itemId"]?.GetValue<string>() ?? itemId ?? string.Empty;
    }

    /// <summary>The service's answer data when it saved; otherwise the row's reason.</summary>
    private static JsonNode? Ok(PlatformDataAccessResult answer, string field) => answer.Outcome switch
    {
        PlatformDataAccessOutcome.Ok => JsonSerializer.SerializeToNode(answer.Data, Json),
        PlatformDataAccessOutcome.Refused => throw Invalid(answer.Errors?.Keys.FirstOrDefault() is { Length: > 0 } key ? key : field),
        PlatformDataAccessOutcome.NotFound => throw new DataTransferException(DataTransferCodes.TargetChanged, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest),
        _ => throw Invalid(field),
    };

    /// <summary>Every platform schema and policy here, as the file carries them.</summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct)
    {
        _schemaIds.Clear();
        _schemaItems.Clear();
        var here = new List<TransferExisting>();
        var schemas = JsonSerializer.SerializeToNode((await service.GetSchemasAsync(ct).ConfigureAwait(false)).Data, Json) as JsonArray ?? [];
        foreach (var schema in schemas.OfType<JsonObject>())
        {
            var id = Text(schema, "id");
            var name = Text(schema, "schemaName")?.Trim();
            if (id is null || name is null) continue;
            _schemaIds[name] = id;
            var item = SchemaItemOf(name, schema);
            _schemaItems[name] = item;
            here.Add(new TransferExisting(id, KeyOfSchema(name), item));

            var policies = JsonSerializer.SerializeToNode((await service.GetPoliciesAsync(id, ct).ConfigureAwait(false)).Data, Json) as JsonArray ?? [];
            foreach (var policy in policies.OfType<JsonObject>())
            {
                if (Text(policy, "itemId") is not { } policyId || Text(policy, "policyName")?.Trim() is not { } policyName) continue;
                here.Add(new TransferExisting(policyId, KeyOfPolicy(name, policyName), PolicyItemOf(name, policy)));
            }
        }

        return here;
    }

    /// <summary>The schema's name and its four access levels, by name.</summary>
    internal static JsonObject SchemaItemOf(string schemaName, JsonObject schema)
    {
        var item = new JsonObject { ["kind"] = KindSchema, ["schemaName"] = schemaName };
        foreach (var (field, _) in _levels)
        {
            item[field] = schema[field] is JsonValue v && v.TryGetValue<int>(out var level) ? ((SchemaAccessLevel)level).ToString() : null;
        }

        return item;
    }

    /// <summary>The policy without its id, dates or schema id; the schema by name; empty optional values left out.</summary>
    internal static JsonObject PolicyItemOf(string schemaName, JsonObject policy)
    {
        var item = new JsonObject
        {
            ["kind"] = KindPolicy,
            ["schemaName"] = schemaName,
            ["policyName"] = Text(policy, "policyName")!.Trim(),
        };
        if (Text(policy, "policyDescription") is { } description) item["description"] = description;
        item["operation"] = policy["operation"]?.DeepClone();
        item["policyType"] = policy["policyType"]?.DeepClone();
        if (Texts(policy["fieldNames"]) is { Count: > 0 } fields) item["fieldNames"] = new JsonArray([.. fields.Select(f => (JsonNode)f)]);
        if (policy["ruleGroup"] is JsonObject group) item["ruleGroup"] = group.DeepClone();
        item["priority"] = policy["priority"]?.DeepClone();
        item["isAllowPolicy"] = policy["isAllowPolicy"]?.DeepClone();
        return item;
    }

    private static SchemaAccessLevel? Level(JsonObject item, string field) => Enum<SchemaAccessLevel>(item, field);

    private static TEnum? Enum<TEnum>(JsonObject item, string field) where TEnum : struct, Enum =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && System.Enum.TryParse<TEnum>(text, true, out var parsed) && System.Enum.IsDefined(parsed)
            ? parsed
            : null;

    private static string KeyOfSchema(string schema) => $"{KindSchema}:{schema}";

    private static string KeyOfPolicy(string schema, string policy) => $"{KindPolicy}:{schema}/{policy}";

    private static string? Kind(JsonObject item) => Text(item, "kind") is { } kind && (kind == KindSchema || kind == KindPolicy) ? kind : null;

    private static List<string> Texts(JsonNode? node) =>
        [.. (node as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var text) ? text.Trim() : null).OfType<string>().Where(t => t.Length > 0)];

    /// <summary>Text as the item has it; null when blank.</summary>
    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

public static class PlatformDataAccessTransferServiceCollectionExtensions
{
    /// <summary>
    /// The platform data access transfer area (Api and the os worker part). The service is added only when not there
    /// yet: the Api has it from <c>AddConfigurationServices</c>.
    /// </summary>
    public static IServiceCollection AddPlatformDataAccessTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IPlatformDataAccessService, PlatformDataAccessService>();
        return services.AddNameKeyTransfer<PlatformDataAccessTransferArea, PlatformDataAccessTransferItems>();
    }
}
