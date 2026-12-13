using System.Text;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;
using Blocks.Secrets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Workflow.DomainService.Transfer;

namespace Workflow.DomainService.Tests.Transfer;

internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>Builders shared by the workflow transfer tests: S1's real helper (secrets mocked: every name is missing) and items.</summary>
internal static class TransferTestKit
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);

    public static DataTransferHelper Helper(int maxItems = 200, long maxBytes = 5 * 1024 * 1024) => new(
        Options.Create(new DataTransferOptions { MaxImportItems = maxItems, MaxImportFileBytes = maxBytes }),
        Mock.Of<ISecretService>(),
        Mock.Of<ITenants>(),
        new FixedTime(Now),
        NullLogger<DataTransferHelper>.Instance);

    /// <summary>An authenticated context with roles, installed for the test.</summary>
    public static void SetContext(string tenantId = "t1", string userId = "u1", params string[] roles) =>
        BlocksContext.SetContext(BlocksContext.Create(
            tenantId: tenantId,
            roles: [.. roles],
            userId: userId,
            isAuthenticated: true,
            requestUri: "https://localhost/test",
            organizationId: "org-1",
            expireOn: DateTime.UtcNow.AddHours(1),
            email: "user@example.com",
            permissions: [],
            userName: "user",
            phoneNumber: string.Empty,
            displayName: "User",
            oauthToken: string.Empty,
            originalTenantId: tenantId,
            applicationDomain: "test.example.com",
            impersonated: false,
            impersonationSessionId: string.Empty), true);

    /// <summary>A node the import accepts.</summary>
    public static JsonObject Node(string id, string type, JsonObject? parameters = null, string category = "action") => new()
    {
        ["id"] = id,
        ["name"] = id,
        ["category"] = category,
        ["type"] = type,
        ["version"] = "v1",
        ["position"] = new JsonObject { ["x"] = 1, ["y"] = 2 },
        ["parameters"] = parameters ?? [],
        ["settings"] = new JsonObject(),
    };

    public static JsonObject Edge(string source, string target) => new()
    {
        ["id"] = $"e-{source}-{target}",
        ["source"] = source,
        ["target"] = target,
        ["sourceHandle"] = "source",
        ["targetHandle"] = "target",
    };

    public static JsonObject Item(string name, IEnumerable<JsonObject> nodes, IEnumerable<JsonObject>? edges = null, JsonObject? settings = null, string? sourceId = null)
    {
        var item = new JsonObject
        {
            ["name"] = name,
            ["description"] = "about " + name,
            ["settings"] = settings ?? [],
            ["nodes"] = new JsonArray([.. nodes.Select(n => (JsonNode)n)]),
            ["edges"] = new JsonArray([.. (edges ?? []).Select(e => (JsonNode)e)]),
        };
        if (sourceId is not null) item["sourceId"] = sourceId;
        return item;
    }

    public static JsonObject Alert(string workflowId) => new() { ["alert"] = new JsonObject { ["isEnabled"] = true, ["mode"] = "Workflow", ["workflowId"] = workflowId } };

    public static JsonObject ErrorTrigger(string id = "err") => Node(id, "errorTrigger", category: "trigger");

    public static IFormFile File(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var file = new Mock<IFormFile>();
        file.SetupGet(f => f.Length).Returns(bytes.Length);
        file.Setup(f => f.OpenReadStream()).Returns(() => new MemoryStream(bytes));
        return file.Object;
    }

    public static PreviewWarning? Warning(this PreviewRow row, string code, string? field = null) =>
        row.Warnings.FirstOrDefault(w => w.Code == code && (field is null || w.Field == field));

    public static PreviewField? Field(this PreviewRow row, string field) => row.Fields.FirstOrDefault(f => f.Field == field);
}

/// <summary>A target project in memory: what exists, and every call made.</summary>
internal sealed class FakeTargetReader : IWorkflowImportTargetReader
{
    public Dictionary<string, IReadOnlyList<string>> Functions { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Proxies { get; } = [];
    public HashSet<string> ProxySlugs { get; } = [];
    public HashSet<string> Actions { get; } = [];
    public HashSet<string> Collections { get; } = [];
    public HashSet<string> Schemas { get; } = [];
    public HashSet<string> Roles { get; } = [];
    public HashSet<string> Permissions { get; } = [];
    public HashSet<string> Users { get; } = [];
    public HashSet<string> ClientCredentials { get; } = [];
    public HashSet<string> Templates { get; } = [];
    public HashSet<string> NotificationConfigs { get; } = [];
    public HashSet<string> Files { get; } = [];
    public HashSet<string> AlertTargets { get; } = [];
    public HashSet<string> Organizations { get; } = [];
    public Dictionary<string, int> NameCounts { get; } = new(StringComparer.Ordinal);
    public List<string> Calls { get; } = [];

    private Task<IReadOnlySet<string>> Among(string call, HashSet<string> existing, IReadOnlyCollection<string> values)
    {
        Calls.Add(call);
        return Task.FromResult<IReadOnlySet<string>>(values.Where(existing.Contains).ToHashSet(StringComparer.Ordinal));
    }

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FunctionRoutesAsync(CancellationToken ct)
    {
        Calls.Add(nameof(FunctionRoutesAsync));
        return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(Functions);
    }

    public Task<IReadOnlySet<string>> ExistingProxiesAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Among(nameof(ExistingProxiesAsync), Proxies, ids);
    public Task<IReadOnlySet<string>> ExistingProxySlugsAsync(IReadOnlyCollection<string> slugs, CancellationToken ct) => Among(nameof(ExistingProxySlugsAsync), ProxySlugs, slugs);
    public Task<IReadOnlySet<string>> ExistingActionsAsync(IReadOnlyCollection<string> names, CancellationToken ct) => Among(nameof(ExistingActionsAsync), Actions, names);
    public Task<IReadOnlySet<string>> ExistingCollectionsAsync(IReadOnlyCollection<string> names, CancellationToken ct) => Among(nameof(ExistingCollectionsAsync), Collections, names);
    public Task<IReadOnlySet<string>> ExistingSchemasAsync(IReadOnlyCollection<string> names, CancellationToken ct) => Among(nameof(ExistingSchemasAsync), Schemas, names);
    public Task<IReadOnlySet<string>> ExistingRolesAsync(IReadOnlyCollection<string> slugs, CancellationToken ct) => Among(nameof(ExistingRolesAsync), Roles, slugs);
    public Task<IReadOnlySet<string>> ExistingPermissionsAsync(IReadOnlyCollection<string> resources, CancellationToken ct) => Among(nameof(ExistingPermissionsAsync), Permissions, resources);
    public Task<IReadOnlySet<string>> ExistingUsersAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Among(nameof(ExistingUsersAsync), Users, ids);
    public Task<IReadOnlySet<string>> ExistingClientCredentialsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Among(nameof(ExistingClientCredentialsAsync), ClientCredentials, ids);
    public Task<IReadOnlySet<string>> ExistingMailTemplatesAsync(IReadOnlyCollection<string> names, CancellationToken ct) => Among(nameof(ExistingMailTemplatesAsync), Templates, names);
    public Task<IReadOnlySet<string>> ExistingNotificationConfigsAsync(IReadOnlyCollection<string> names, CancellationToken ct) => Among(nameof(ExistingNotificationConfigsAsync), NotificationConfigs, names);
    public Task<IReadOnlySet<string>> ExistingFilesAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Among(nameof(ExistingFilesAsync), Files, ids);
    public Task<IReadOnlySet<string>> ExistingAlertTargetsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Among(nameof(ExistingAlertTargetsAsync), AlertTargets, ids);
    public Task<IReadOnlySet<string>> ExistingOrganizationsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Among(nameof(ExistingOrganizationsAsync), Organizations, ids);

    public Task<IReadOnlyList<PreviewOption>> EnabledOrganizationsAsync(CancellationToken ct)
    {
        Calls.Add(nameof(EnabledOrganizationsAsync));
        return Task.FromResult<IReadOnlyList<PreviewOption>>([.. Organizations.Select(o => new PreviewOption { Value = o, Label = o })]);
    }

    public Task<IReadOnlyDictionary<string, int>> WorkflowNamesCountAsync(IReadOnlyCollection<string> names, CancellationToken ct)
    {
        Calls.Add(nameof(WorkflowNamesCountAsync));
        return Task.FromResult<IReadOnlyDictionary<string, int>>(names.Where(NameCounts.ContainsKey).ToDictionary(n => n, n => NameCounts[n], StringComparer.Ordinal));
    }
}
