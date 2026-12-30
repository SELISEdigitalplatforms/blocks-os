using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Identifier.DomainService.Access.Transfer;

/// <summary>
/// Roles and permissions read and written straight in the project's database (<c>Roles</c>, <c>Permissions</c>), in the
/// context's tenant and organization. Writes follow IAM's own rules: the same checks, slugs, lowercase resources and
/// <see cref="Role.Count"/>. IAM's events are not sent: no copy to the other organizations and no activity entry.
/// </summary>
public sealed class IamTransferDatabase(IDbContextProvider db) : IIamTransferClient
{
    public const string RolesCollection = "Roles";
    public const string PermissionsCollection = "Permissions";
    private const string _defaultOrganization = "default";
    private const int _maxNameLength = 150;
    private const int _maxSlugLength = 200;

    private IMongoCollection<Role> Roles => db.GetCollection<Role>(RolesCollection);

    private IMongoCollection<Permission> Permissions => db.GetCollection<Permission>(PermissionsCollection);

    public async Task<IReadOnlyList<IamTransferRole>> GetRolesAsync(CancellationToken ct)
    {
        var filter = Builders<Role>.Filter.Eq(r => r.OrganizationId, Organization()) & Builders<Role>.Filter.Ne(r => r.IsArchived, true);
        var roles = await Roles.Find(filter).ToListAsync(ct).ConfigureAwait(false);
        return [.. roles.Where(r => !string.IsNullOrWhiteSpace(r.ItemId) && !string.IsNullOrWhiteSpace(r.Slug))
            .Select(r => new IamTransferRole(r.ItemId, string.IsNullOrWhiteSpace(r.Name) ? r.Slug : r.Name, r.Slug, r.Description, r.CreatedFromDefault, r.OrganizationId))];
    }

    public async Task<IReadOnlyList<IamTransferPermission>> GetPermissionsAsync(string? roleSlug, CancellationToken ct)
    {
        var filter = Builders<Permission>.Filter.Eq(p => p.OrganizationId, Organization()) & Builders<Permission>.Filter.Ne(p => p.IsArchived, true);
        if (roleSlug is not null) filter &= Builders<Permission>.Filter.AnyEq(p => p.Roles, roleSlug);
        var permissions = await Permissions.Find(filter).ToListAsync(ct).ConfigureAwait(false);
        return [.. permissions.Where(p => !string.IsNullOrWhiteSpace(p.ItemId) && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => new IamTransferPermission(
                p.ItemId, p.Name, p.Resource, p.ResourceGroup, (int)p.Type, p.Description, p.Tags ?? [], (int)p.PermissionSeverity, p.IsBuiltIn))];
    }

    /// <summary>IAM's checks for a new permission, then the permission in the default organization, as IAM makes it.</summary>
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "IAM stores resources and role slugs in lowercase.")]
    public async Task<IamTransferResult> CreatePermissionAsync(IamTransferPermission permission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(permission);
        var resource = (permission.Resource ?? string.Empty).ToLowerInvariant();
        var type = (ResourceType)permission.Type;
        if (string.IsNullOrWhiteSpace(permission.Name) || permission.Name.Length > _maxNameLength) return Refused("Name");
        if (type == ResourceType.None) return Refused("Type");
        if (string.IsNullOrWhiteSpace(resource) || resource.Contains(' ', StringComparison.Ordinal)) return Refused("Resource");
        if (type == ResourceType.Endpoint && !IsEndpoint(resource)) return Refused("Resource");
        if (string.IsNullOrWhiteSpace(permission.ResourceGroup) || permission.ResourceGroup.Contains(' ', StringComparison.Ordinal)) return Refused("ResourceGroup");
        if (await Permissions.Find(p => p.Resource == resource).AnyAsync(ct).ConfigureAwait(false)) return Refused("Resource");

        var context = BlocksContext.GetContext();
        var now = DateTime.UtcNow;
        var created = new Permission
        {
            ItemId = Guid.NewGuid().ToString(),
            CreatedDate = now,
            CreatedBy = context?.UserId,
            LastUpdatedDate = now,
            LastUpdatedBy = context?.UserId,
            Name = permission.Name,
            Description = permission.Description ?? string.Empty,
            Type = type,
            Resource = resource,
            ResourceGroup = permission.ResourceGroup,
            Tags = [.. permission.Tags],
            IsBuiltIn = false,
            PermissionSeverity = (PermissionSeverity)permission.Severity,
            DependentPermissions = [],
            OrganizationId = _defaultOrganization,
        };
        await Permissions.InsertOneAsync(created, cancellationToken: ct).ConfigureAwait(false);
        return new IamTransferResult(true, created.ItemId);
    }

    /// <summary>IAM's checks for a new role (name free in the organization, slug free), then the role, as IAM makes it.</summary>
    public async Task<IamTransferResult> CreateRoleAsync(string name, string slug, string? description, CancellationToken ct)
    {
        var organization = Organization();
        if (string.IsNullOrWhiteSpace(name) || name.Length > _maxNameLength) return Refused("Name");
        if (await NameTakenAsync(name, organization, null, ct).ConfigureAwait(false)) return Refused("Name");
        var stored = await SlugAsync(slug, organization, ct).ConfigureAwait(false);
        if (stored is null) return Refused("Slug");

        var context = BlocksContext.GetContext();
        var now = DateTime.UtcNow;
        var role = new Role
        {
            ItemId = Guid.NewGuid().ToString(),
            CreatedDate = now,
            CreatedBy = context?.UserId,
            LastUpdatedDate = now,
            LastUpdatedBy = context?.UserId,
            OrganizationId = organization,
            Name = name,
            Description = description ?? string.Empty,
            Slug = stored,
        };
        await Roles.InsertOneAsync(role, cancellationToken: ct).ConfigureAwait(false);
        return new IamTransferResult(true, role.ItemId);
    }

    public async Task<IamTransferResult> UpdateRoleAsync(string itemId, string name, string? description, CancellationToken ct)
    {
        var role = await Roles.Find(r => r.ItemId == itemId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (role is null || role.IsArchived) return Refused("Role");
        if (string.IsNullOrWhiteSpace(name) || name.Length > _maxNameLength) return Refused("Name");
        if (await NameTakenAsync(name, role.OrganizationId, role.ItemId, ct).ConfigureAwait(false)) return Refused("Name");

        var update = Builders<Role>.Update
            .Set(r => r.Name, name)
            .Set(r => r.Description, description ?? string.Empty)
            .Set(r => r.LastUpdatedDate, DateTime.UtcNow)
            .Set(r => r.LastUpdatedBy, BlocksContext.GetContext()?.UserId);
        await Roles.UpdateOneAsync(r => r.ItemId == itemId, update, cancellationToken: ct).ConfigureAwait(false);
        return new IamTransferResult(true, itemId);
    }

    /// <summary>Adds the role's slug to each permission (never removes one), then recounts the role, as IAM does.</summary>
    public async Task<IamTransferResult> AddPermissionsAsync(string slug, IReadOnlyCollection<string> permissionIds, string? organizationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(permissionIds);
        var organization = string.IsNullOrWhiteSpace(organizationId) ? Organization() : organizationId;
        var role = await Roles.Find(r => r.Slug == slug && r.OrganizationId == organization).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (role is null || role.IsArchived) return Refused("Role");

        var inRole = Builders<Permission>.Filter.Eq(p => p.OrganizationId, organization) & Builders<Permission>.Filter.In(p => p.ItemId, permissionIds);
        await Permissions.UpdateManyAsync(inRole, Builders<Permission>.Update.AddToSet(p => p.Roles, slug), cancellationToken: ct).ConfigureAwait(false);

        var granted = Builders<Permission>.Filter.AnyEq(p => p.Roles, slug)
            & Builders<Permission>.Filter.Eq(p => p.OrganizationId, organization)
            & Builders<Permission>.Filter.Ne(p => p.IsArchived, true);
        var count = await Permissions.CountDocumentsAsync(granted, cancellationToken: ct).ConfigureAwait(false);
        await Roles.UpdateOneAsync(r => r.ItemId == role.ItemId, Builders<Role>.Update.Set(r => r.Count, count), cancellationToken: ct).ConfigureAwait(false);
        return new IamTransferResult(true, role.ItemId);
    }

    private static string Organization()
    {
        var organization = BlocksContext.GetContext()?.OrganizationId;
        return string.IsNullOrWhiteSpace(organization) ? _defaultOrganization : organization;
    }

    private static bool IsEndpoint(string resource)
    {
        var parts = resource.Split("::");
        return parts.Length == 3 && parts.All(p => !string.IsNullOrWhiteSpace(p));
    }

    private static IamTransferResult Refused(string field) => new(false, Errors: new Dictionary<string, string> { [field] = "Invalid" });

    /// <summary>A role of this name (any case) in the organization, not archived and not made from a default; IAM's rule.</summary>
    private async Task<bool> NameTakenAsync(string name, string organization, string? exceptId, CancellationToken ct)
    {
        var filter = Builders<Role>.Filter.Regex(r => r.Name, new BsonRegularExpression($"^{Regex.Escape(name.Trim())}$", "i"))
            & Builders<Role>.Filter.Eq(r => r.OrganizationId, organization)
            & Builders<Role>.Filter.Ne(r => r.CreatedFromDefault, true)
            & Builders<Role>.Filter.Ne(r => r.IsArchived, true);
        if (exceptId is not null) filter &= Builders<Role>.Filter.Ne(r => r.ItemId, exceptId);
        return await Roles.Find(filter).AnyAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The slug to store, as IAM derives it: lowercase; in the default organization as given, elsewhere with a fragment of
    /// the organization id. Null when it is taken (archived roles too) or not a valid slug.
    /// </summary>
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "IAM stores resources and role slugs in lowercase.")]
    private async Task<string?> SlugAsync(string slug, string organization, CancellationToken ct)
    {
        var normalized = (slug ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0 || normalized.Length > _maxSlugLength || normalized.Contains(' ', StringComparison.Ordinal)) return null;
        if (organization == _defaultOrganization)
        {
            return await Roles.Find(r => r.Slug == normalized).AnyAsync(ct).ConfigureAwait(false) ? null : normalized;
        }

        var fragment = organization.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        for (var length = 8; length <= fragment.Length; length += 4)
        {
            var candidate = $"{normalized}_{fragment[..length]}";
            var holders = await Roles.Find(r => r.Slug == candidate).ToListAsync(ct).ConfigureAwait(false);
            if (holders.Count == 0) return candidate;
            if (holders.Any(r => string.Equals(r.OrganizationId, organization, StringComparison.OrdinalIgnoreCase))) return null;
        }

        return null;
    }
}
