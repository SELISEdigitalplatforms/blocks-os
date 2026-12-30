using Blocks.Billing;
using Blocks.Genesis;
using Localization.DomainService.Services;

namespace Api.Composition.BillingGuard;

/// <summary>
/// The translation AI with billing around it: every answered suggestion is reported as one AI credit. With
/// <paramref name="checkFirst"/> (the Worker, whose bulk translations make thousands of calls after one request) each call asks
/// billing first and a refused one answers nothing, so the key keeps its value; in the Api the action's [BillingGuard] has asked.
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
