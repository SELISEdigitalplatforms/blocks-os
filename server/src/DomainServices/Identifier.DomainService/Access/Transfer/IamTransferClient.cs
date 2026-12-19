using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Blocks.Genesis;
using Blocks.Secrets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Identifier.DomainService.Access.Transfer;

/// <summary>A role in IAM, as the IAM roles transfer reads it.</summary>
public sealed record IamTransferRole(string ItemId, string Name, string Slug, string? Description, bool CreatedFromDefault, string? OrganizationId);

/// <summary>A permission in IAM, as the IAM roles transfer reads it.</summary>
public sealed record IamTransferPermission(
    string ItemId, string Name, string? Resource, string? ResourceGroup, int Type, string? Description, IReadOnlyList<string> Tags, int Severity, bool IsBuiltIn);

/// <summary>What IAM answered to a write: its id, or why it refused.</summary>
public sealed record IamTransferResult(bool IsSuccess, string? ItemId = null, IReadOnlyDictionary<string, string>? Errors = null);

/// <summary>
/// IAM's own role and permission endpoints, as the console calls them, so IAM's rules apply to every write. Each call is
/// made as the signed-in user: with their request's token in the Api, and in the worker with the token of the user who
/// started the job (the job's <see cref="BlocksContext"/>). When a delegation grant is set (a migration step, a worker
/// job), the call carries the grant's token and the context's tenant instead.
/// </summary>
public interface IIamTransferClient
{
    Task<IReadOnlyList<IamTransferRole>> GetRolesAsync(CancellationToken ct);

    /// <summary>The permissions here; with a role slug, only the ones that role has.</summary>
    Task<IReadOnlyList<IamTransferPermission>> GetPermissionsAsync(string? roleSlug, CancellationToken ct);

    Task<IamTransferResult> CreatePermissionAsync(IamTransferPermission permission, CancellationToken ct);

    Task<IamTransferResult> CreateRoleAsync(string name, string slug, string? description, CancellationToken ct);

    Task<IamTransferResult> UpdateRoleAsync(string itemId, string name, string? description, CancellationToken ct);

    /// <summary>Adds the permissions (by id) to the role; never removes one.</summary>
    Task<IamTransferResult> AddPermissionsAsync(string slug, IReadOnlyCollection<string> permissionIds, string? organizationId, CancellationToken ct);
}

/// <summary>IAM's MFA, sign-in page template and authentication settings, as the console reads and saves them.</summary>
public interface IIamSettingsTransferClient
{
    /// <summary>GET <c>mfa/config</c>.</summary>
    Task<JsonObject?> GetMfaConfigAsync(CancellationToken ct);

    /// <summary>POST <c>mfa/config</c>: a field left out keeps its value.</summary>
    Task<IamTransferResult> SaveMfaConfigAsync(JsonObject config, CancellationToken ct);

    /// <summary>GET <c>oidc-template</c>'s <c>template</c>; null when the project has none.</summary>
    Task<JsonObject?> GetOidcTemplateAsync(CancellationToken ct);

    /// <summary>PUT <c>oidc-template</c>: replaces the whole template.</summary>
    Task<IamTransferResult> SaveOidcTemplateAsync(JsonObject oidcTemplate, CancellationToken ct);

    /// <summary>GET <c>auth/config</c>.</summary>
    Task<JsonObject?> GetAuthConfigAsync(CancellationToken ct);

    /// <summary>POST <c>auth/config</c>: a field left out (or zero) keeps its value.</summary>
    Task<IamTransferResult> SaveAuthConfigAsync(JsonObject config, CancellationToken ct);
}

public sealed class IamTransferClient(
    IHttpClientFactory clients, IConfiguration configuration, IHttpContextAccessor? context = null, IDelegatedTokenProvider? tokens = null)
    : IIamTransferClient, IIamSettingsTransferClient
{
    public const string HttpClientName = nameof(IamTransferClient);

    private const int _pageSize = 100;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<IamTransferRole>> GetRolesAsync(CancellationToken ct)
    {
        var roles = await PagesAsync<RoleDto>("iam/roles", page => new { page, pageSize = _pageSize, filter = new { search = string.Empty } }, ct).ConfigureAwait(false);
        return [.. roles.Where(r => !string.IsNullOrWhiteSpace(r.ItemId) && !string.IsNullOrWhiteSpace(r.Slug) && r.IsArchived != true)
            .Select(r => new IamTransferRole(r.ItemId!, r.Name ?? r.Slug!, r.Slug!, r.Description, r.CreatedFromDefault == true, r.OrganizationId))];
    }

    public async Task<IReadOnlyList<IamTransferPermission>> GetPermissionsAsync(string? roleSlug, CancellationToken ct)
    {
        string[] roles = roleSlug is null ? [] : [roleSlug];
        var permissions = await PagesAsync<PermissionDto>(
            "iam/permissions", page => new { page, pageSize = _pageSize, roles, filter = new { search = string.Empty, isBuiltIn = string.Empty } }, ct).ConfigureAwait(false);
        return [.. permissions.Where(p => !string.IsNullOrWhiteSpace(p.ItemId) && !string.IsNullOrWhiteSpace(p.Name) && p.IsArchived != true)
            .Select(p => new IamTransferPermission(p.ItemId!, p.Name!, p.Resource, p.ResourceGroup, p.Type ?? 0, p.Description, p.Tags ?? [], p.PermissionSeverity ?? 0, p.IsBuiltIn == true))];
    }

    public Task<IamTransferResult> CreatePermissionAsync(IamTransferPermission permission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(permission);
        return WriteAsync("iam/permissions/create", new
        {
            name = permission.Name,
            type = permission.Type,
            description = permission.Description ?? string.Empty,
            resource = permission.Resource ?? string.Empty,
            resourceGroup = permission.ResourceGroup ?? string.Empty,
            tags = permission.Tags,
            dependentPermissions = Array.Empty<string>(),
            isBuiltIn = false,
            permissionSeverity = permission.Severity,
        }, ct);
    }

    public async Task<IamTransferResult> CreateRoleAsync(string name, string slug, string? description, CancellationToken ct)
    {
        var (result, body) = await PostAsync("iam/roles/create", new { name, slug, description = description ?? string.Empty, confirmDuplicateName = false }, ct).ConfigureAwait(false);
        // Other organizations may have a role of this name: IAM asks once to confirm, as the console does.
        if (!result.IsSuccess && body?.RequiresDuplicateNameConfirmation == true)
        {
            (result, _) = await PostAsync("iam/roles/create", new { name, slug, description = description ?? string.Empty, confirmDuplicateName = true }, ct).ConfigureAwait(false);
        }

        return result;
    }

    public Task<IamTransferResult> UpdateRoleAsync(string itemId, string name, string? description, CancellationToken ct) =>
        WriteAsync("iam/roles/update", new { itemId, name, description = description ?? string.Empty }, ct);

    public Task<IamTransferResult> AddPermissionsAsync(string slug, IReadOnlyCollection<string> permissionIds, string? organizationId, CancellationToken ct) =>
        WriteAsync("iam/roles/assign-permissions", new { slug, addPermissions = permissionIds, removePermissions = Array.Empty<string>(), organizationId = organizationId ?? string.Empty }, ct);

    private async Task<IamTransferResult> WriteAsync(string path, object body, CancellationToken ct) =>
        (await PostAsync(path, body, ct).ConfigureAwait(false)).Result;

    public Task<JsonObject?> GetMfaConfigAsync(CancellationToken ct) => GetAsync("mfa/config", ct);

    /// <summary>IAM answers the saved config, not <c>isSuccess</c>: its status says.</summary>
    public async Task<IamTransferResult> SaveMfaConfigAsync(JsonObject config, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, "mfa/config", config, answersSuccess: false, ct).ConfigureAwait(false)).Result;

    public async Task<JsonObject?> GetOidcTemplateAsync(CancellationToken ct) =>
        (await GetAsync("oidc-template", ct).ConfigureAwait(false))?["template"] as JsonObject;

    public async Task<IamTransferResult> SaveOidcTemplateAsync(JsonObject oidcTemplate, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Put, "oidc-template", oidcTemplate, answersSuccess: true, ct).ConfigureAwait(false)).Result;

    public Task<JsonObject?> GetAuthConfigAsync(CancellationToken ct) => GetAsync("auth/config", ct);

    public Task<IamTransferResult> SaveAuthConfigAsync(JsonObject config, CancellationToken ct) => WriteAsync("auth/config", config, ct);

    /// <summary>Throws when IAM does not answer, so a review never mistakes "unreachable" for "none".</summary>
    private async Task<JsonObject?> GetAsync(string path, CancellationToken ct)
    {
        using var request = await RequestAsync(HttpMethod.Get, path, ct).ConfigureAwait(false);
        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonObject>(_json, ct).ConfigureAwait(false);
    }

    private Task<(IamTransferResult Result, MutationDto? Body)> PostAsync(string path, object body, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, path, body, answersSuccess: true, ct);

    private async Task<(IamTransferResult Result, MutationDto? Body)> SendAsync(HttpMethod method, string path, object body, bool answersSuccess, CancellationToken ct)
    {
        using var request = await RequestAsync(method, path, ct).ConfigureAwait(false);
        request.Content = JsonContent.Create(body, options: _json);
        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
        MutationDto? answer = null;
        try
        {
            answer = await response.Content.ReadFromJsonAsync<MutationDto>(_json, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // Not IAM's answer shape (e.g. an error page): refused without a reason.
        }

        var ok = response.IsSuccessStatusCode && (!answersSuccess || answer?.IsSuccess == true);
        return (new IamTransferResult(ok, answer?.ItemId, answer?.Errors), answer);
    }

    /// <summary>Every page of an IAM list; throws when IAM does not answer, so a review never mistakes "unreachable" for "empty".</summary>
    private async Task<List<T>> PagesAsync<T>(string path, Func<int, object> body, CancellationToken ct)
    {
        var all = new List<T>();
        for (var page = 0; ; page++)
        {
            using var request = await RequestAsync(HttpMethod.Post, path, ct).ConfigureAwait(false);
            request.Content = JsonContent.Create(body(page), options: _json);
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var list = await response.Content.ReadFromJsonAsync<ListDto<T>>(_json, ct).ConfigureAwait(false);
            var data = list?.Data ?? [];
            all.AddRange(data);
            if (data.Count < _pageSize || (list?.TotalCount is { } total && all.Count >= total)) return all;
        }
    }

    /// <summary>
    /// With a delegation grant (a migration step, a worker job): the grant's token and the context's tenant, so the call
    /// reaches the environment the context is in. Otherwise the incoming request's token and key, else the context's.
    /// </summary>
    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string path, CancellationToken ct)
    {
        var baseUrl = FrontendRuntimeUrl.ResolveIamBaseUrl(configuration, "FrontendRuntime:BLOCKS_IAM_BASE_URL is not configured; IAM settings cannot be transferred.");
        var request = new HttpRequestMessage(method, $"{baseUrl.TrimEnd('/')}/api/{path}");
        var blocks = BlocksContext.GetContext();
        if (DelegatedTokenContext.HasGrant && tokens is not null)
        {
            var token = await tokens.GetTokenAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(token)) request.Headers.TryAddWithoutValidation("Authorization", Bearer(token));
            if (!string.IsNullOrWhiteSpace(blocks?.TenantId)) request.Headers.TryAddWithoutValidation("X-Blocks-Key", blocks.TenantId);
            return request;
        }

        var incoming = context?.HttpContext?.Request;
        var authorization = incoming?.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authorization) && !string.IsNullOrWhiteSpace(blocks?.OAuthToken))
        {
            authorization = Bearer(blocks.OAuthToken);
        }

        if (!string.IsNullOrWhiteSpace(authorization)) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        var key = incoming?.Headers["X-Blocks-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key)) key = blocks?.TenantId;
        if (!string.IsNullOrWhiteSpace(key)) request.Headers.TryAddWithoutValidation("X-Blocks-Key", key);
        return request;
    }

    private static string Bearer(string token) => token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token : $"Bearer {token}";

    private sealed class ListDto<T>
    {
        public List<T>? Data { get; set; }

        public long? TotalCount { get; set; }
    }

    private sealed class MutationDto
    {
        public bool IsSuccess { get; set; }

        public string? ItemId { get; set; }

        public Dictionary<string, string>? Errors { get; set; }

        public bool RequiresDuplicateNameConfirmation { get; set; }
    }

    private sealed class RoleDto
    {
        public string? ItemId { get; set; }

        public string? Name { get; set; }

        public string? Slug { get; set; }

        public string? Description { get; set; }

        public bool? CreatedFromDefault { get; set; }

        public bool? IsArchived { get; set; }

        public string? OrganizationId { get; set; }
    }

    private sealed class PermissionDto
    {
        public string? ItemId { get; set; }

        public string? Name { get; set; }

        public string? Resource { get; set; }

        public string? ResourceGroup { get; set; }

        public int? Type { get; set; }

        public string? Description { get; set; }

        public List<string>? Tags { get; set; }

        [JsonConverter(typeof(SeverityConverter))]
        public int? PermissionSeverity { get; set; }

        public bool? IsBuiltIn { get; set; }

        public bool? IsArchived { get; set; }
    }

    /// <summary>IAM sends the severity as a number or by name (None, Critical, High, Medium, Low).</summary>
    private sealed class SeverityConverter : JsonConverter<int?>
    {
        private static readonly string[] _names = ["None", "Critical", "High", "Medium", "Low"];

        public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.Number => reader.GetInt32(),
            JsonTokenType.String when reader.GetString() is { } text =>
                int.TryParse(text, out var number) ? number : Array.FindIndex(_names, n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : 0,
            _ => null,
        };

        public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            if (value is { } v) writer.WriteNumberValue(v);
            else writer.WriteNullValue();
        }
    }
}
