using Blocks.Billing;
using Blocks.Genesis;
using Localization.DomainService.Services;

namespace Api.Composition.BillingGuard;

/// <summary>
/// The translation AI with billing around it: every answered suggestion is reported as one AI credit. With
/// <paramref name="checkFirst"/> (the Worker, whose bulk translations make thousands of calls after one request) each call asks
/// billing first and a refused one answers nothing, so the key keeps its value; in the Api the action's [BillingGuard] has asked.
/// A batch counts one credit per translated text too, however few AI calls it took, and translates only what the plan has credits for.
/// </summary>
internal sealed class MeteredAssistantService(
    IAssistantService inner, IBillingGuardClient guard, IBillingUsageReporter usage, bool checkFirst) : IAssistantService
{
    public const string Source = "blocks-os-translation";

    public Task<string> AiCompletion(AiCompletionRequest request) => inner.AiCompletion(request);

    public async Task<SuggestionResult> SuggestTranslation(SuggestLanguageRequest query)
    {
        var tenantId = BlocksContext.GetContext()?.TenantId;
        if (checkFirst && (await guard.CheckTenantAsync(tenantId ?? string.Empty, BillingOperations.AiUse).ConfigureAwait(false)).IsDenied)
        {
            return new SuggestionResult();
        }

        var result = await inner.SuggestTranslation(query).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(result?.Content)) await usage.ReportAiUseAsync(tenantId, 1, Source).ConfigureAwait(false);
        return result!;
    }

    public async Task<BatchSuggestionResult> SuggestTranslations(IReadOnlyList<SuggestLanguageRequest> queries)
    {
        ArgumentNullException.ThrowIfNull(queries);
        var tenantId = BlocksContext.GetContext()?.TenantId;
        var paid = await PaidForAsync(tenantId, queries).ConfigureAwait(false);
        if (paid == 0) return new BatchSuggestionResult { Results = [.. queries.Select(_ => new SuggestionResult())] };

        // A prefix, so that the positions in the batch's events stay those of the queries.
        var result = await inner.SuggestTranslations(paid == queries.Count ? queries : [.. queries.Take(paid)]).ConfigureAwait(false);
        await usage.ReportAiUseAsync(tenantId, result.Results.Count(r => !string.IsNullOrWhiteSpace(r?.Content)), Source).ConfigureAwait(false);
        return paid == queries.Count
            ? result
            : new BatchSuggestionResult { Results = [.. result.Results, .. queries.Skip(paid).Select(_ => new SuggestionResult())], Stats = result.Stats };
    }

    // Not async: the scope must open in the caller's own flow.
    public Task<IAsyncDisposable> BeginModelScopeAsync() => inner.BeginModelScopeAsync();

    /// <summary>How many of the queries, from the first, the plan has credits for (a blank text needs none).</summary>
    private async Task<int> PaidForAsync(string? tenantId, IReadOnlyList<SuggestLanguageRequest> queries)
    {
        var texts = queries.Count(NeedsCredit);
        if (!checkFirst || texts == 0) return queries.Count;
        var outcome = await guard.CheckTenantAsync(tenantId ?? string.Empty, BillingOperations.AiUse, texts).ConfigureAwait(false);
        if (!outcome.IsDenied) return queries.Count;

        var left = outcome.Decision is { Reason: _planLimit, Limit: { } limit, Used: { } used } ? limit - used : 0;
        var paid = 0;
        for (; paid < queries.Count; paid++)
        {
            if (NeedsCredit(queries[paid]) && --left < 0) break;
        }

        return paid;
    }

    private const string _planLimit = "plan_limit";

    private static bool NeedsCredit(SuggestLanguageRequest? query) => !string.IsNullOrWhiteSpace(query?.SourceText);
}

internal static class MeteredAssistantRegistration
{
    /// <summary>Puts <see cref="MeteredAssistantService"/> around the registered <see cref="IAssistantService"/>, if there is one.</summary>
    public static IServiceCollection MeterAssistant(this IServiceCollection services, bool checkFirst)
    {
        var inner = services.LastOrDefault(d => d.ServiceType == typeof(IAssistantService) && !d.IsKeyedService);
        if (inner is null) return services;
        services.Remove(inner);
        services.Add(ServiceDescriptor.Describe(
            typeof(IAssistantService),
            sp => new MeteredAssistantService(
                (IAssistantService)(inner.ImplementationInstance
                    ?? inner.ImplementationFactory?.Invoke(sp)
                    ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)),
                sp.GetRequiredService<IBillingGuardClient>(), sp.GetRequiredService<IBillingUsageReporter>(), checkFirst),
            inner.Lifetime));
        return services;
    }
}
