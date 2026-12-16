using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MongoDB.Bson;

namespace Identifier.DomainService.Access.Transfer;

/// <summary>
/// The project's sign-in settings in IAM (environment migration), two items found by kind: the OIDC sign-in page
/// template (<c>oidc-template</c>) and the authentication configuration (<c>auth-config</c>), written through IAM's own
/// <c>oidc-template</c> and <c>auth/config</c>.
/// </summary>
public sealed class AuthenticationTransferArea : TransferArea
{
    public const string Name = "authentication";

    public override string Area => Name;

    public override string Format => "blocks.os.authentication";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Iam";

    public override string JobQueue => IamTransferArea.Queue;
}

/// <summary>The item logic of <see cref="AuthenticationTransferArea"/>.</summary>
public sealed class AuthenticationTransferItems(IIamSettingsTransferClient iam) : TransferItems
{
    public const string KindOidcTemplate = "oidc-template";
    public const string KindAuthConfig = "auth-config";

    /// <summary>
    /// The <c>auth/config</c> fields IAM saves. Left out: its id, the project's public certificate path and the account
    /// action base URL, which belong to the project (its tenant and its domains).
    /// </summary>
    internal static readonly string[] AuthConfigFields =
    [
        "refreshTokenValidForNumberMinutes",
        "absoluteRefreshTokenValidForNumberMinutes",
        "accessTokenValidForNumberMinutes",
        "rememberMeRefreshTokenValidForNumberMinutes",
        "getNumberOfWrongAttemptsToLockTheAccount",
        "accountLockDurationInMinutes",
        "accountActivationPath",
        "accountVerificationPath",
        "recoverAccountPath",
        "isOidcEnabled",
        "useAccountActionBaseUrlAsDefault",
        "activationUrlLifetimeInMinutes",
        "recoverAccountUrlLifetimeInMinutes",
        "logoutOnPasswordChange",
        "passwordStrengthCheckerRegex",
        "passwordStrengthCheckerMessage",
        "passwordPolicyMinLength",
        "passwordPolicyMaxLength",
        "passwordPolicyRequireUppercase",
        "passwordPolicyRequireLowercase",
        "passwordPolicyRequireNumbers",
        "passwordPolicyRequireSpecialChars",
        "passwordPolicyMessage",
        "collectPasswordOnActivation",
        "defaultLanguage",
        "confirmSsoSignUp",
        "emailFirstSignIn",
    ];

    public override string Area => AuthenticationTransferArea.Name;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = await HereAsync(ct).ConfigureAwait(false);
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item["kind"] is JsonValue value && value.TryGetValue<string>(out var kind) && kind is KindOidcTemplate or KindAuthConfig ? kind : null;
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync(ct).ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>A template needs its template; the configuration needs nothing more (IAM keeps a field left out).</summary>
    public override Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        foreach (var review in items.Where(r => !r.IsBlocked && KeyOf(r.Item) == KindOidcTemplate && r.Item["template"] is not JsonObject))
        {
            review.Block(DataTransferCodes.ValidationFailed, new Dictionary<string, JsonNode?> { ["field"] = "template" });
        }

        return Task.CompletedTask;
    }

    /// <summary>The project has none yet: saving it creates it (a new configuration gets a new id).</summary>
    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var id = KeyOf(item) == KindAuthConfig ? ObjectId.GenerateNewId().ToString() : KindOidcTemplate;
        await SaveAsync(id, item, ct).ConfigureAwait(false);
        return id;
    }

    public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        return SaveAsync(existing.Id, item, ct);
    }

    private async Task SaveAsync(string id, JsonObject item, CancellationToken ct)
    {
        IamTransferResult answer;
        string field;
        if (KeyOf(item) == KindOidcTemplate)
        {
            answer = await iam.SaveOidcTemplateAsync((JsonObject)item["template"]!.DeepClone(), ct).ConfigureAwait(false);
            field = "template";
        }
        else
        {
            var body = Pick(item);
            body["itemId"] = id;
            answer = await iam.SaveAuthConfigAsync(body, ct).ConfigureAwait(false);
            field = "accessTokenValidForNumberMinutes";
        }

        if (!answer.IsSuccess) throw Invalid(answer.Errors?.Keys.FirstOrDefault() is { Length: > 0 } key ? Camel(key) : field);
    }

    /// <summary>The template and the configuration here, as the file carries them; one IAM has not got is left out.</summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct)
    {
        var here = new List<TransferExisting>();
        if (await iam.GetOidcTemplateAsync(ct).ConfigureAwait(false) is { } template)
        {
            here.Add(new TransferExisting(KindOidcTemplate, KindOidcTemplate, new JsonObject { ["kind"] = KindOidcTemplate, ["template"] = template.DeepClone() }));
        }

        var config = await iam.GetAuthConfigAsync(ct).ConfigureAwait(false);
        if (config?["itemId"] is JsonValue value && value.TryGetValue<string>(out var itemId) && !string.IsNullOrWhiteSpace(itemId))
        {
            var item = new JsonObject { ["kind"] = KindAuthConfig };
            foreach (var (field, node) in Pick(config)) item[field] = node?.DeepClone();
            here.Add(new TransferExisting(itemId, KindAuthConfig, item));
        }

        return here;
    }

    /// <summary>The saved fields that have a value, in a fixed order.</summary>
    private static JsonObject Pick(JsonObject source)
    {
        var picked = new JsonObject();
        foreach (var field in AuthConfigFields)
        {
            if (source[field] is { } node) picked[field] = node.DeepClone();
        }

        return picked;
    }

    private static string Camel(string field) => field.Length == 0 ? field : char.ToLowerInvariant(field[0]) + field[1..];
}

public static class AuthenticationTransferServiceCollectionExtensions
{
    /// <summary>The sign-in settings transfer area (Api and the os worker part) and its IAM client.</summary>
    public static IServiceCollection AddAuthenticationTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient(IamTransferClient.HttpClientName);
        services.AddHttpContextAccessor();
        services.TryAddScoped<IIamSettingsTransferClient, IamTransferClient>();
        return services.AddNameKeyTransfer<AuthenticationTransferArea, AuthenticationTransferItems>();
    }
}
