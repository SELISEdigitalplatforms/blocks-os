using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Cloud.DomainService.Repositories;
using Cloud.DomainService.Requests;
using Cloud.DomainService.Responses;
using Cloud.DomainService.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.ApiEndpoints.Transfer;

/// <summary>
/// The captcha and MFA switches of the project's API endpoints (story #258, build order 8). Update only: an endpoint
/// is found by its resource (<c>service::controller::action</c>) and only its two switches change; an endpoint that is
/// not here is blocked (<c>NOT_FOUND_HERE</c>).
/// </summary>
public sealed class ApiEndpointSettingsTransferArea : TransferArea
{
    public const string Name = "api-endpoint-settings";

    public override string Area => Name;

    public override string Format => "blocks.os.api-endpoint-settings";

    public override int FormatVersion => 1;

    public override TransferAreaKind Kind => TransferAreaKind.UpdateOnly;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "ApiSettings";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;
}

/// <summary>The item logic of <see cref="ApiEndpointSettingsTransferArea"/>: one endpoint's resource and switches.</summary>
public sealed class ApiEndpointSettingsTransferItems(IApiEndpointConfigService endpoints) : TransferItems
{
    private const int PageSize = 500;

    public override string Area => ApiEndpointSettingsTransferArea.Name;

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
        return item["resource"] is JsonValue v && v.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync(ct).ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>Update only: an endpoint not here is blocked, in the preview and again in the job.</summary>
    public override Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        foreach (var review in items.Where(r => !r.IsBlocked && r.Existing is null))
        {
            review.Block(DataTransferCodes.NotFoundHere);
        }

        return Task.CompletedTask;
    }

    public override Task<string> CreateAsync(JsonObject item, CancellationToken ct) =>
        throw new DataTransferException(DataTransferCodes.NotFoundHere, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest);

    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        var answer = await endpoints.UpdateAsync(new UpdateApiEndpointConfigRequest
        {
            ItemId = existing.Id,
            IsCaptchaRequired = Flag(item, "captchaRequired"),
            IsMfaRequired = Flag(item, "mfaRequired"),
        }).ConfigureAwait(false);
        if (!answer.IsSuccess) throw new DataTransferException(DataTransferCodes.TargetChanged, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest);
    }

    /// <summary>Every endpoint here (all pages), as the file carries it.</summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct)
    {
        var all = new List<TransferExisting>();
        for (var page = 0; ; page++)
        {
            ct.ThrowIfCancellationRequested();
            var answer = await endpoints.GetListAsync(new GetApiEndpointConfigsRequest { Page = page, PageSize = PageSize }).ConfigureAwait(false);
            var rows = answer.Data?.ToList() ?? [];
            all.AddRange(rows
                .Where(e => !string.IsNullOrWhiteSpace(e.ItemId) && !string.IsNullOrWhiteSpace(e.Resource))
                .Select(e => new TransferExisting(e.ItemId, e.Resource.Trim(), ItemOf(e))));
            if (rows.Count < PageSize || (page + 1L) * PageSize >= answer.TotalCount) return all;
        }
    }

    /// <summary>The resource and the two switches; nothing else of the permission.</summary>
    internal static JsonObject ItemOf(ApiEndpointConfigResponse endpoint) => new()
    {
        ["resource"] = endpoint.Resource.Trim(),
        ["captchaRequired"] = endpoint.IsCaptchaRequired,
        ["mfaRequired"] = endpoint.IsMFARequired,
    };

    private static bool Flag(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}

public static class ApiEndpointSettingsTransferServiceCollectionExtensions
{
    /// <summary>
    /// The API endpoint settings transfer area (Api and the os worker part). The endpoint settings service is added only
    /// when not there yet: the Api has it from <c>AddCloudDomainServices</c>.
    /// </summary>
    public static IServiceCollection AddApiEndpointSettingsTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IApiEndpointConfigRepository, ApiEndpointConfigRepository>();
        services.TryAddSingleton<IApiEndpointConfigService, ApiEndpointConfigService>();
        return services.AddNameKeyTransfer<ApiEndpointSettingsTransferArea, ApiEndpointSettingsTransferItems>();
    }
}
