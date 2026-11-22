using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Workers;
using Data.Worker;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Services.RegexAssistant;
using Functions.DomainService.Services;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.Worker;
using Logic.Worker;
using MailBoxSync.Worker;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monitor.Worker;
using Os.Worker;
using Scheduler.Worker;

namespace Worker;

/// <summary>
/// The seven parts of the composed worker (design §1, §2, §4) and how they are put into one process: the parts named in
/// <c>Worker:Modules</c>, each registered with its area's configuration view, and one message configuration merged from
/// theirs. The shared message types (<c>BlocksAction</c>, <c>PublishScheduleCommand</c>) get no <c>IConsumer</c> here:
/// two parts handle each, and Genesis allows one consumer per type (routers follow).
/// </summary>
public static class WorkerComposition
{
    /// <summary>
    /// Every part, in registration and message-merge order. Logic is last: on RabbitMQ the last subscription's prefetch
    /// counts for every consumer, and logic's node queues need theirs (design §1).
    /// </summary>
    public static IReadOnlyList<IWorkerPart> Parts { get; } = Create(cloudBuildSecret: null, localizationSecret: null);

    /// <summary>The <c>Worker:Modules</c> names, in <see cref="Parts"/> order.</summary>
    public static IReadOnlyList<string> Modules { get; } = [.. Parts.Select(p => p.Module)];

    /// <summary>The parts named in <paramref name="modules"/>, in <see cref="Parts"/> order.</summary>
    public static IReadOnlyList<IWorkerPart> Select(IReadOnlySet<string> modules) => Select(Parts, modules);

    /// <param name="cloudBuildSecret">Data's vault secret, read by <c>Main</c>; tests pass none.</param>
    /// <param name="localizationSecret">Localization's vault secret, read by <c>Main</c>; tests pass none.</param>
    internal static IReadOnlyList<IWorkerPart> Create(ICloudBuildSecret? cloudBuildSecret, ILocalizationSecret? localizationSecret) =>
    [
        new OsWorkerPart(),
        new DataWorkerPart(cloudBuildSecret),
        new LocalizationWorkerPart(localizationSecret),
        new SchedulerWorkerPart(),
        new MailBoxSyncWorkerPart(),
        new MonitorWorkerPart(),
        new LogicWorkerPart(),
    ];

    internal static IReadOnlyList<IWorkerPart> Select(IReadOnlyList<IWorkerPart> parts, IReadOnlySet<string> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return [.. parts.Where(p => modules.Contains(p.Module))];
    }

    /// <summary>
    /// The selected parts' subscriptions in one configuration. Process-wide settings (Service Bus prefetch and
    /// concurrency, the connection) are logic's when logic runs, else the first part's (design §1).
    /// </summary>
    public static MessageConfiguration CreateMessageConfiguration(IReadOnlyList<IWorkerPart> parts, IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(secret);

        var logic = parts.Select((part, index) => (part, index)).FirstOrDefault(p => p.part is LogicWorkerPart);
        var processSettingsFrom = logic.part is null ? 0 : logic.index;
        return MessageConfigurationMerger.Merge(
            [.. parts.Select(p => (p.CreateMessageConfiguration(secret), p.DeclareOnlyQueues))], processSettingsFrom);
    }

    /// <summary>
    /// Registers each part through <see cref="AreaViewRegistration.AddWithAreaView"/> with its area's view, then
    /// re-registers the part's factory registrations that would otherwise read the root configuration (see
    /// <see cref="UseAreaViewForFactories"/>).
    /// </summary>
    public static void AddServices(IServiceCollection services, IReadOnlyList<IWorkerPart> parts, AreaConfiguration areas, IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(areas);

        foreach (var part in parts)
        {
            var view = areas.For(part.Area);
            services.AddWithAreaView(view, s => part.AddServices(s, view, secret));
            UseAreaViewForFactories(services, part, view);
        }
    }

    /// <summary>
    /// The parts' factory registrations that resolve <see cref="IConfiguration"/> (or build a type that takes it) from the
    /// provider, which <c>AddWithAreaView</c> does not rewrite: each is registered again with the part's view, as the
    /// Api's areas do (<c>LocalizationArea</c>, <c>DataArea</c>, <c>LogicArea</c>).
    /// <list type="bullet">
    /// <item>localization: <see cref="IAssistantService"/> (<c>AiCompletionUrl</c>, <c>ChatGptTemperature</c>, <c>Salt</c>).</item>
    /// <item>data: the typed client <see cref="IRegexAssistantService"/> (<c>AiCompletionUrl</c>, <c>ChatGptTemperature</c>, <c>Salt</c>).</item>
    /// <item>logic: <see cref="ISecretResolver"/>, chosen by <c>Functions:SecretResolver</c>; the HTTP resolver reads
    /// <c>Functions:BlocksOsBaseUrl</c>.</item>
    /// </list>
    /// </summary>
    private static void UseAreaViewForFactories(IServiceCollection services, IWorkerPart part, IConfiguration view)
    {
        switch (part)
        {
            case LocalizationWorkerPart:
                services.Replace(ServiceDescriptor.Singleton<IAssistantService>(sp => ActivatorUtilities.CreateInstance<AssistantService>(
                    sp, view, sp.GetRequiredService<IHttpClientFactory>().CreateClient(AssistantService.HttpClientName))));
                break;

            case DataWorkerPart:
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IRegexAssistantService)).ToList())
                {
                    services.Remove(descriptor);
                }

                services.AddHttpClient<IRegexAssistantService, RegexAssistantService>((httpClient, provider) =>
                    ActivatorUtilities.CreateInstance<RegexAssistantService>(provider, httpClient, view));
                break;

            case LogicWorkerPart:
                services.Replace(ServiceDescriptor.Singleton<ISecretResolver>(sp =>
                    string.Equals(view["Functions:SecretResolver"], "nuget", StringComparison.OrdinalIgnoreCase)
                        ? ActivatorUtilities.CreateInstance<NugetSecretResolver>(sp)
                        : ActivatorUtilities.CreateInstance<BlocksOsHttpSecretResolver>(sp, view)));
                break;
        }
    }
}
