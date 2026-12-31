using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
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

/// <summary>The project's roles and permissions, as the IAM roles transfer reads and writes them (<see cref="IamTransferDatabase"/>).</summary>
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
    : IIamSettingsTransferClient
{
    public const string HttpClientName = nameof(IamTransferClient);

    /// <summary>blocks-iam's refusal to switch MFA off while API Verification rules need it: <c>{ error, count }</c>.</summary>
    public const string MfaRequiredByApiRules = "mfa_required_by_api_rules";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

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
        return (new IamTransferResult(ok, answer?.ItemId, ErrorsOf(ok, answer)), answer);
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

    // Besides { errors }, a refusal can be { error, count } (the MFA refusal of blocks-iam): read as { error: count }.
    private static Dictionary<string, string>? ErrorsOf(bool ok, MutationDto? answer)
    {
        if (ok || answer is null || answer.Errors is not null || answer.Error is not { ValueKind: JsonValueKind.String } error
            || string.IsNullOrWhiteSpace(error.GetString()))
        {
            return answer?.Errors;
        }

        var count = answer.Count is { ValueKind: JsonValueKind.Number or JsonValueKind.String } value ? value.ToString() : string.Empty;
        return new Dictionary<string, string>(StringComparer.Ordinal) { [error.GetString()!] = count };
    }

    private static string Bearer(string token) => token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token : $"Bearer {token}";

    private sealed class MutationDto
    {
        public bool IsSuccess { get; set; }

        public string? ItemId { get; set; }

        public Dictionary<string, string>? Errors { get; set; }

        // Read loosely, so that another shape of these two fields never makes a known answer unreadable.
        public JsonElement? Error { get; set; }

        public JsonElement? Count { get; set; }
    }
}
