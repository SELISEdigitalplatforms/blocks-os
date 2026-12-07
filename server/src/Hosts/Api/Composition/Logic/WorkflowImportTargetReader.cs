using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;
using Configuration.DomainService.Organizations;
using DataGateway.DomainService.Services;
using Functions.DomainService.TenantApp.Catalog;
using Mail.DomainService.Mails;
using Mail.DomainService.Template.Services;
using MongoDB.Bson;
using MongoDB.Driver;
using Proxy.DomainService.Repositories;
using Storage.DomainService.Services;
using Workflow.DomainService.Actions;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Transfer;
using NotificationConfigurations = DomainService.Configuration.Services.IConfigurationRepository;

namespace Api.Composition.Logic;

/// <summary>
/// The workflow import's target lookups (spec #284 6.6) over the domain services that own them, for the context tenant.
/// Existence and picker options only: no stored value, and never a client secret, leaves this class. This file is
/// compiled into the Api (preview) and the Worker (apply job), so the two cannot drift.
/// </summary>
internal sealed class WorkflowImportTargetReader : IWorkflowImportTargetReader
{
    private const int _organizationOptions = 100;
    private const int _templatePageSize = 100;
    private const int _namePageSize = 200;

    private readonly IDeployedFunctionCatalog _functions;
    private readonly IProxyRepository _proxies;
    private readonly IActionsRepository _actions;
    private readonly ISchemaDefinitionService _schemas;
    private readonly IDbContextProvider _databases;
    private readonly IClientCredentialRepository _clientCredentials;
    private readonly ITemplateService _templates;
    private readonly NotificationConfigurations _notificationConfigurations;
    private readonly IFileManagementService _files;
    private readonly IOrganizationReader _organizations;
    private readonly IWorkflowRepository _workflows;

    public WorkflowImportTargetReader(
        IDeployedFunctionCatalog functions,
        IProxyRepository proxies,
        IActionsRepository actions,
        ISchemaDefinitionService schemas,
        IDbContextProvider databases,
        IClientCredentialRepository clientCredentials,
        ITemplateService templates,
        NotificationConfigurations notificationConfigurations,
        IFileManagementService files,
        IOrganizationReader organizations,
        IWorkflowRepository workflows)
    {
        _functions = functions;
        _proxies = proxies;
        _actions = actions;
        _schemas = schemas;
        _databases = databases;
        _clientCredentials = clientCredentials;
        _templates = templates;
        _notificationConfigurations = notificationConfigurations;
        _files = files;
        _organizations = organizations;
        _workflows = workflows;
    }

    private static string TenantId => BlocksContext.GetContext()?.TenantId ?? string.Empty;

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FunctionRoutesAsync(CancellationToken ct)
    {
        var deployed = await _functions.ListAsync(TenantId, ct).ConfigureAwait(false);
        return deployed.Functions
            .GroupBy(f => f.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.SelectMany(f => f.Routes).Select(r => $"{r.Method.ToUpperInvariant()} {r.Path}")], StringComparer.Ordinal);
    }

    public Task<IReadOnlySet<string>> ExistingProxiesAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
        WhereAsync(ids, async id => await _proxies.GetAsync(TenantId, id).ConfigureAwait(false) is not null);

    public Task<IReadOnlySet<string>> ExistingProxySlugsAsync(IReadOnlyCollection<string> slugs, CancellationToken ct) =>
        WhereAsync(slugs, async slug => await _proxies.GetBySlugAsync(TenantId, slug).ConfigureAwait(false) is not null);

    public async Task<IReadOnlySet<string>> ExistingActionsAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        var actions = await _actions.GetAllAsync(ct).ConfigureAwait(false);
        return Among(names, actions.Select(a => a.Name));
    }

    public async Task<IReadOnlySet<string>> ExistingCollectionsAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        var collections = await _schemas.GetEntityCollectionsAsync().ConfigureAwait(false);
        return Among(names, collections.Data?.Collections.Select(c => c.CollectionName) ?? []);
    }

    public async Task<IReadOnlySet<string>> ExistingSchemasAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        var collections = await _schemas.GetEntityCollectionsAsync().ConfigureAwait(false);
        return Among(names, collections.Data?.Collections.Select(c => c.Name) ?? []);
    }

    public Task<IReadOnlySet<string>> ExistingRolesAsync(IReadOnlyCollection<string> slugs, CancellationToken ct) =>
        ExistingInAsync("Roles", "Slug", slugs, ct);

    public Task<IReadOnlySet<string>> ExistingPermissionsAsync(IReadOnlyCollection<string> resources, CancellationToken ct) =>
        ExistingInAsync("Permissions", "Resource", resources, ct);

    public Task<IReadOnlySet<string>> ExistingUsersAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
        ExistingInAsync("Users", "_id", ids, ct);

    public Task<IReadOnlySet<string>> ExistingClientCredentialsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
        WhereAsync(ids, async id => await _clientCredentials.GetClientCredentialAsync(TenantId, id).ConfigureAwait(false) is not null);

    public Task<IReadOnlySet<string>> ExistingMailTemplatesAsync(IReadOnlyCollection<string> names, CancellationToken ct) =>
        WhereAsync(names, async name =>
        {
            // The search is a pattern: the name is escaped, then matched exactly.
            var page = await _templates.GetAllTemplatesAsync(new GetAllTemplates
            {
                PageNumber = 0,
                PageSize = _templatePageSize,
                SearchKey = System.Text.RegularExpressions.Regex.Escape(name),
            }).ConfigureAwait(false);
            return page?.Templates?.Any(t => string.Equals(t.Name, name, StringComparison.Ordinal)) == true;
        });

    public Task<IReadOnlySet<string>> ExistingNotificationConfigsAsync(IReadOnlyCollection<string> names, CancellationToken ct) =>
        WhereAsync(names, async name => await _notificationConfigurations.GetByNameAsync(name).ConfigureAwait(false) is not null);

    public async Task<IReadOnlySet<string>> ExistingFilesAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var files = await _files.ResolveZipSourcesAsync([.. ids], authorize: false, ct).ConfigureAwait(false);
        return Among(ids, files.Select(f => f.FileId));
    }

    public async Task<IReadOnlySet<string>> ExistingAlertTargetsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var visible = await _workflows.GetVisibleWorkflowIdsAsync(TenantId, ids, hasErrorTrigger: true).ConfigureAwait(false);
        return Among(ids, visible);
    }

    public Task<IReadOnlySet<string>> ExistingOrganizationsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) =>
        _organizations.GetEnabledAmongAsync(ids, ct);

    public async Task<IReadOnlyList<PreviewOption>> EnabledOrganizationsAsync(CancellationToken ct)
    {
        var page = await _organizations.GetEnabledPageAsync(null, _organizationOptions, ct).ConfigureAwait(false);
        return [.. page.Select(o => new PreviewOption { Value = o.ItemId, Label = o.Name })];
    }

    public async Task<IReadOnlyDictionary<string, int>> WorkflowNamesCountAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(names);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            // The search matches part of a name: only exact names are counted.
            var page = await _workflows.GetAllWorkflowsAsync(TenantId, _namePageSize, 0, name, null, null, null).ConfigureAwait(false);
            var count = page.Count(w => string.Equals(w.Name, name, StringComparison.Ordinal));
            if (count > 0) counts[name] = count;
        }

        return counts;
    }

    /// <summary>The values whose stored field (<paramref name="field"/>) is in the given collection of the tenant database.</summary>
    private async Task<IReadOnlySet<string>> ExistingInAsync(string collectionName, string field, IReadOnlyCollection<string> values, CancellationToken ct)
    {
        var collection = _databases.GetDatabase(TenantId).GetCollection<BsonDocument>(collectionName);
        var found = await collection
            .Find(Builders<BsonDocument>.Filter.In(field, values))
            .Project(Builders<BsonDocument>.Projection.Include(field))
            .ToListAsync(ct).ConfigureAwait(false);
        return Among(values, found.Select(d => d.GetValue(field, BsonNull.Value)).Where(v => v.IsString).Select(v => v.AsString));
    }

    private static async Task<IReadOnlySet<string>> WhereAsync(IReadOnlyCollection<string> values, Func<string, Task<bool>> exists)
    {
        ArgumentNullException.ThrowIfNull(values);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (await exists(value).ConfigureAwait(false)) found.Add(value);
        }

        return found;
    }

    private static HashSet<string> Among(IReadOnlyCollection<string> values, IEnumerable<string?> existing)
    {
        ArgumentNullException.ThrowIfNull(values);
        var set = existing.OfType<string>().ToHashSet(StringComparer.Ordinal);
        return values.Where(set.Contains).ToHashSet(StringComparer.Ordinal);
    }
}
