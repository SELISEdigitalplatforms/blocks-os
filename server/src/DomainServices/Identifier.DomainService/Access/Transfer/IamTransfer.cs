using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Identifier.DomainService.Access.Transfer;

/// <summary>
/// The project's IAM roles and permissions in one file (story #258, build order 11): <c>{ kind: "permission" | "role" }</c>,
/// written through IAM's own endpoints. A permission carries the slugs of its roles and a role the names of its
/// permissions, and each brings the other: importing a permission creates its roles that are not here (from their rows in
/// the file) and adds it to them; importing a role creates its permissions that are not here (from their rows in the
/// file) and adds them to it. Add only: never removes a permission from a role and never changes a permission's
/// definition here. A row the user did not tick that is still written this way is reported created or updated, not
/// skipped. A permission naming a role slug that more than one role here has is blocked (<c>AMBIGUOUS_MATCH</c>).
/// Permissions are found by name, roles by slug, in any project. Built-in permissions are never
/// exported (every project has them) but a role may name them.
/// </summary>
public sealed class IamTransferArea : TransferArea
{
    public const string Name = "iam";

    /// <summary>The os worker part's transfer queue (Configuration's <c>Constants.DataTransferQueue</c>), which runs this area's jobs.</summary>
    public const string Queue = "blocks_os_data_transfer_listener";

    public override string Area => Name;

    public override string Format => "blocks.os.iam-roles-permissions";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Iam";

    public override string JobQueue => Queue;
}

/// <summary>The item logic of <see cref="IamTransferArea"/>, through <see cref="IIamTransferClient"/>.</summary>
public sealed class IamTransferItems(IIamTransferClient iam) : TransferItems
{
    public const string KindPermission = "permission";
    public const string KindRole = "role";

    /// <summary>Every permission here by name (read with the items, again after a permission is created).</summary>
    private Dictionary<string, IamTransferPermission>? _permissions;

    /// <summary>Every role here by item id (read with the items).</summary>
    private readonly Dictionary<string, IamTransferRole> _roles = new(StringComparer.Ordinal);

    /// <summary>The valid permission rows of the file by name, kept by <see cref="CheckAsync"/> to create one a role needs.</summary>
    private readonly Dictionary<string, JsonObject> _filePermissions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The valid role rows of the file by slug, kept by <see cref="CheckAsync"/> to create one a permission needs.</summary>
    private readonly Dictionary<string, JsonObject> _fileRoles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Roles made in this job by slug, so a later row of the same role adds to it instead of making it again.</summary>
    private readonly Dictionary<string, IamTransferRole> _madeRoles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Items created or changed while writing another row, by key, so an unticked row is not reported skipped.</summary>
    private readonly Dictionary<string, TransferWrittenByOtherRow> _written = new(StringComparer.OrdinalIgnoreCase);

    public override TransferWrittenByOtherRow? WrittenByOtherRow(string key) => _written.GetValueOrDefault(key);

    public override string Area => IamTransferArea.Name;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = (await HereAsync(ct).ConfigureAwait(false)).Where(e => !e.BuiltIn).ToList();
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Kind(item) switch
        {
            KindPermission when Text(item, "name")?.Trim() is { } name => KeyOf(KindPermission, name),
            KindRole when Text(item, "slug")?.Trim() is { } slug => KeyOf(KindRole, slug),
            _ => null,
        };
    }

    public override string? NameOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Text(item, "name") ?? Text(item, "slug");
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync(ct).ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>
    /// A new permission needs a resource, and a permission here is never changed: one whose definition differs is
    /// blocked (<c>UPDATE_NOT_ALLOWED</c>); only its roles may differ. A role needs a name. Each role a permission names
    /// and each permission a role names must be here or come in the file.
    /// </summary>
    public override async Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        var permissionsHere = await PermissionsAsync(ct).ConfigureAwait(false);
        if (_roles.Count == 0) await HereAsync(ct).ConfigureAwait(false);
        var rolesHere = _roles.Values.GroupBy(r => r.Slug.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        _filePermissions.Clear();
        _fileRoles.Clear();
        foreach (var review in items.Where(r => !r.IsBlocked))
        {
            if (Kind(review.Item) == KindPermission)
            {
                if (review.Existing is not null)
                {
                    if (!JsonNode.DeepEquals(Definition(review.Existing.Item), Definition(review.Item))) review.Block(DataTransferCodes.UpdateNotAllowed);
                }
                else if (Text(review.Item, "resource") is null)
                {
                    review.Block(DataTransferCodes.ValidationFailed, new Dictionary<string, JsonNode?> { ["field"] = "resource" });
                }
            }
            else if (Text(review.Item, "name") is null)
            {
                review.Block(DataTransferCodes.ValidationFailed, new Dictionary<string, JsonNode?> { ["field"] = "name" });
            }

            if (review.IsBlocked) continue;
            if (Kind(review.Item) == KindPermission) _filePermissions.TryAdd(Text(review.Item, "name")!.Trim(), review.Item);
            else _fileRoles.TryAdd(Text(review.Item, "slug")!.Trim(), review.Item);
        }

        foreach (var review in items.Where(r => !r.IsBlocked))
        {
            if (Kind(review.Item) == KindPermission
                && Texts(review.Item["roles"]).FirstOrDefault(r => rolesHere.GetValueOrDefault(r) > 1) is { } twice)
            {
                review.Block(DataTransferCodes.AmbiguousMatch, new Dictionary<string, JsonNode?> { ["kind"] = KindRole, ["name"] = twice });
                continue;
            }

            var (kind, missing) = Kind(review.Item) == KindPermission
                ? (KindRole, Texts(review.Item["roles"]).FirstOrDefault(r => !rolesHere.ContainsKey(r) && !_fileRoles.ContainsKey(r)))
                : (KindPermission, Texts(review.Item["permissions"]).FirstOrDefault(p => !permissionsHere.ContainsKey(p) && !_filePermissions.ContainsKey(p)));
            if (missing is not null)
            {
                review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = kind, ["name"] = missing });
            }
        }
    }

    /// <summary>Permissions first, then the roles that name them.</summary>
    public override int OrderOf(JsonObject item) => Kind(item) == KindPermission ? 0 : 1;

    /// <summary>
    /// A permission is created, then added to its roles (a role not here is created first, from its row in the file).
    /// A role is created (or, when a permission row of this job made it, found), then given its permissions (a permission
    /// not here is created first, from its row in the file).
    /// </summary>
    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Kind(item) == KindPermission)
        {
            var created = await CreatePermissionAsync(item, ct).ConfigureAwait(false);
            await AddToRolesAsync(created, [], item, ct).ConfigureAwait(false);
            return created;
        }

        var slug = Text(item, "slug")!.Trim();
        var role = await RoleAsync(slug, item, ct).ConfigureAwait(false);
        var has = (await iam.GetPermissionsAsync(slug, ct).ConfigureAwait(false)).Select(p => p.Name);
        await AddPermissionsAsync(role, has, item, ct).ConfigureAwait(false);
        return role.ItemId;
    }

    /// <summary>
    /// A permission here is added to the roles of the file it is not in yet (its definition never changes). A role's
    /// name and description are updated (not a built-in one's) and its missing permissions added. Nothing is removed.
    /// </summary>
    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        if (Kind(item) == KindPermission)
        {
            await AddToRolesAsync(existing.Id, Texts(existing.Item["roles"]), item, ct).ConfigureAwait(false);
            return;
        }

        if (_roles.Count == 0) await HereAsync(ct).ConfigureAwait(false);
        if (!_roles.TryGetValue(existing.Id, out var role)) throw new DataTransferException(DataTransferCodes.TargetChanged, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest);

        var name = Text(item, "name")!.Trim();
        var description = Text(item, "description");
        if (!role.CreatedFromDefault && (name != role.Name || (description ?? string.Empty) != (role.Description ?? string.Empty)))
        {
            Saved(await iam.UpdateRoleAsync(role.ItemId, name, description, ct).ConfigureAwait(false), "name");
        }

        await AddPermissionsAsync(role, Texts(existing.Item["permissions"]), item, ct).ConfigureAwait(false);
    }

    private async Task<string> CreatePermissionAsync(JsonObject item, CancellationToken ct)
    {
        var created = Saved(await iam.CreatePermissionAsync(PermissionOf(item), ct).ConfigureAwait(false), "name");
        _permissions = null;
        return created.ItemId ?? string.Empty;
    }

    /// <summary>Adds the permission to each role of the item it is not in yet; a role not here is made from the file.</summary>
    private async Task AddToRolesAsync(string permissionId, IReadOnlyCollection<string> has, JsonObject item, CancellationToken ct)
    {
        var hasSet = has.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var slug in Texts(item["roles"]).Where(r => !hasSet.Contains(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var role = await RoleAsync(slug, null, ct).ConfigureAwait(false);
            Saved(await iam.AddPermissionsAsync(role.Slug, [permissionId], role.OrganizationId, ct).ConfigureAwait(false), "roles");
            _written.TryAdd(KeyOf(KindRole, role.Slug.Trim()), new TransferWrittenByOtherRow(role.ItemId, Created: false));
        }
    }

    /// <summary>The role with this slug: here, made earlier in this job, or made now from <paramref name="row"/> or its row in the file.</summary>
    private async Task<IamTransferRole> RoleAsync(string slug, JsonObject? row, CancellationToken ct)
    {
        if (_roles.Count == 0) await HereAsync(ct).ConfigureAwait(false);
        var here = _roles.Values.Where(r => string.Equals(r.Slug.Trim(), slug, StringComparison.OrdinalIgnoreCase)).ToList();
        if (here.Count > 1)
        {
            throw new DataTransferException(DataTransferCodes.AmbiguousMatch, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest,
                new Dictionary<string, object?> { ["kind"] = KindRole, ["name"] = slug });
        }

        if (here.Count == 1) return here[0];
        if (_madeRoles.TryGetValue(slug, out var made)) return made;

        var source = row ?? (_fileRoles.TryGetValue(slug, out var fileRole) ? fileRole : throw Missing(KindRole, slug));
        var name = Text(source, "name")!.Trim();
        var description = Text(source, "description");
        var created = Saved(await iam.CreateRoleAsync(name, slug, description, ct).ConfigureAwait(false), "name");
        made = new IamTransferRole(created.ItemId ?? string.Empty, name, slug, description, CreatedFromDefault: false, OrganizationId: null);
        _madeRoles[slug] = made;
        _written[KeyOf(KindRole, slug)] = new TransferWrittenByOtherRow(made.ItemId, Created: true);
        return made;
    }

    /// <summary>Adds the item's permissions the role does not have yet (a permission not here is made from the file); none is removed.</summary>
    private async Task AddPermissionsAsync(IamTransferRole role, IEnumerable<string> has, JsonObject item, CancellationToken ct)
    {
        var hasSet = has.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var add = new List<string>();
        foreach (var name in Texts(item["permissions"]).Where(p => !hasSet.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var permissions = await PermissionsAsync(ct).ConfigureAwait(false);
            if (permissions.TryGetValue(name, out var permission)) add.Add(permission.ItemId);
            else if (_filePermissions.TryGetValue(name, out var row))
            {
                var created = await CreatePermissionAsync(row, ct).ConfigureAwait(false);
                _written[KeyOf(KindPermission, Text(row, "name")!.Trim())] = new TransferWrittenByOtherRow(created, Created: true);
                add.Add(created);
            }
            else throw Missing(KindPermission, name);
        }

        if (add.Count > 0) Saved(await iam.AddPermissionsAsync(role.Slug, add, role.OrganizationId, ct).ConfigureAwait(false), "permissions");
    }

    private static IamTransferResult Saved(IamTransferResult answer, string field) =>
        answer.IsSuccess ? answer : throw Invalid(answer.Errors?.Keys.FirstOrDefault() is { Length: > 0 } key ? Camel(key) : field);

    private async Task<Dictionary<string, IamTransferPermission>> PermissionsAsync(CancellationToken ct) =>
        _permissions ??= (await iam.GetPermissionsAsync(null, ct).ConfigureAwait(false))
            .GroupBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every permission and role here, as the file carries them. A built-in permission is marked built in (blocked, not
    /// exported). A built-in (default) role is not: its added permissions are the project's own, so it is exported
    /// and an import may add permissions to it, but never renames it.
    /// </summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct)
    {
        _permissions = null;
        var all = await PermissionsAsync(ct).ConfigureAwait(false);

        _roles.Clear();
        var roles = new List<TransferExisting>();
        var rolesOf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in await iam.GetRolesAsync(ct).ConfigureAwait(false))
        {
            _roles[role.ItemId] = role;
            var permissions = (await iam.GetPermissionsAsync(role.Slug, ct).ConfigureAwait(false)).Select(p => p.Name.Trim()).ToList();
            roles.Add(new TransferExisting(role.ItemId, KeyOf(KindRole, role.Slug.Trim()), RoleItemOf(role, permissions)));
            foreach (var name in permissions)
            {
                if (!rolesOf.TryGetValue(name, out var slugs)) rolesOf[name] = slugs = [];
                slugs.Add(role.Slug.Trim());
            }
        }

        var here = all.Values
            .Select(p => new TransferExisting(
                p.ItemId,
                KeyOf(KindPermission, p.Name.Trim()),
                PermissionItemOf(p, rolesOf.TryGetValue(p.Name.Trim(), out var slugs) ? slugs : []),
                p.IsBuiltIn))
            .ToList();
        here.AddRange(roles);
        return here;
    }

    /// <summary>Name, resource, group, type, description, tags, severity and the slugs of its roles (sorted); never ids or organizations.</summary>
    internal static JsonObject PermissionItemOf(IamTransferPermission permission, IEnumerable<string> roles)
    {
        var item = new JsonObject { ["kind"] = KindPermission, ["name"] = permission.Name.Trim() };
        Add(item, "resource", permission.Resource);
        Add(item, "resourceGroup", permission.ResourceGroup);
        item["type"] = permission.Type;
        Add(item, "description", permission.Description);
        var tags = permission.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Order(StringComparer.Ordinal).ToList();
        if (tags.Count > 0) item["tags"] = new JsonArray([.. tags.Select(t => (JsonNode)t)]);
        if (permission.Severity != 0) item["permissionSeverity"] = permission.Severity;
        var slugs = roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        item["roles"] = new JsonArray([.. slugs.Select(r => (JsonNode)r)]);
        return item;
    }

    /// <summary>Slug, name, description and the names of its permissions (sorted); never ids, organizations or parents.</summary>
    internal static JsonObject RoleItemOf(IamTransferRole role, IEnumerable<string> permissions)
    {
        var item = new JsonObject { ["kind"] = KindRole, ["slug"] = role.Slug.Trim(), ["name"] = role.Name.Trim() };
        Add(item, "description", role.Description);
        var names = permissions.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        item["permissions"] = new JsonArray([.. names.Select(p => (JsonNode)p)]);
        return item;
    }

    private static IamTransferPermission PermissionOf(JsonObject item) => new(
        string.Empty,
        Text(item, "name")!.Trim(),
        Text(item, "resource")?.Trim(),
        Text(item, "resourceGroup")?.Trim(),
        item["type"] is JsonValue t && t.TryGetValue<int>(out var type) ? type : 0,
        Text(item, "description"),
        Texts(item["tags"]),
        item["permissionSeverity"] is JsonValue s && s.TryGetValue<int>(out var severity) ? severity : 0,
        IsBuiltIn: false);

    /// <summary>A permission row without its roles: the part an import never changes.</summary>
    private static JsonObject Definition(JsonObject item)
    {
        var copy = (JsonObject)item.DeepClone();
        copy.Remove("roles");
        return copy;
    }

    private static void Add(JsonObject item, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) item[field] = value;
    }

    private static string Camel(string field) => field.Length == 0 ? field : char.ToLowerInvariant(field[0]) + field[1..];

    private static string KeyOf(string kind, string value) => $"{kind}:{value}";

    private static string? Kind(JsonObject item) => Text(item, "kind") is { } kind && (kind == KindPermission || kind == KindRole) ? kind : null;

    private static List<string> Texts(JsonNode? node) =>
        [.. (node as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var text) ? text.Trim() : null).OfType<string>().Where(t => t.Length > 0)];

    /// <summary>Text as the item has it; null when blank.</summary>
    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

public static class IamTransferServiceCollectionExtensions
{
    /// <summary>The IAM roles and permissions transfer area (Api and the os worker part) and its IAM client.</summary>
    public static IServiceCollection AddIamTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient(IamTransferClient.HttpClientName);
        services.AddHttpContextAccessor();
        services.TryAddScoped<IIamTransferClient, IamTransferClient>();
        return services.AddNameKeyTransfer<IamTransferArea, IamTransferItems>();
    }
}
