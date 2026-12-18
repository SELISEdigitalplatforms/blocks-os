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
using Worker.Routing;

namespace Worker;

/// <summary>
/// The seven parts of the composed worker (design §1, §2, §4) and how they are put into one process: the parts named in
/// <c>Worker:Modules</c>, each registered with its area's configuration view, and one message configuration merged from
/// theirs. When more than one selected part has handlers, every consumed message type goes through one
/// <see cref="QueueRouter{T}"/>, which sends each message to the handler of the part that binds the queue it came from
/// (design §3, Task 5), and on RabbitMQ each part's serial queues share one lane (<see cref="PartLanes"/>, ruling R11).
/// With at most one, the part's consumers are registered as its old host registered them (ruling R12).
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
    /// concurrency, the connection) are logic's when logic runs, else the first part's (design §1). With
    /// <paramref name="partLanes"/> (the host routes), every consumed RabbitMQ subscription runs in parallel and the
    /// parts' lanes keep each part's own serial queues one message at a time (<see cref="PartLanes.RunSideBySide"/>).
    /// </summary>
    public static MessageConfiguration CreateMessageConfiguration(IReadOnlyList<IWorkerPart> parts, IBlocksSecret secret, bool partLanes)
    {
        var merged = Merge(parts, secret);
        return partLanes ? PartLanes.RunSideBySide(merged) : merged;
    }

    /// <summary>The parts' message configurations merged as they are, before <see cref="PartLanes.RunSideBySide"/>.</summary>
    private static MessageConfiguration Merge(IReadOnlyList<IWorkerPart> parts, IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(secret);

        var logic = parts.Select((part, index) => (part, index)).FirstOrDefault(p => p.part is LogicWorkerPart);
        var processSettingsFrom = logic.part is null ? 0 : logic.index;
        return MessageConfigurationMerger.Merge(
            [.. parts.Select(p => (p.CreateMessageConfiguration(secret), p.DeclareOnlyQueues))], processSettingsFrom);
    }

    /// <summary>
    /// Registers each part through <see cref="AreaViewRegistration.AddWithAreaView"/> with its area's view, re-registers
    /// the part's factory registrations that would otherwise read the root configuration (see
    /// <see cref="UseAreaViewForFactories"/>), and takes its message handlers out as factories. Then, when more than one
    /// part has handlers, puts one <see cref="QueueRouter{T}"/> in front of each consumed message type
    /// (<see cref="QueueRouting"/>) with the parts' lanes (<see cref="PartLanes"/>: on for RabbitMQ, none for Service Bus);
    /// otherwise puts the handlers' type registrations back as the part added them (no router, lane or source queue
    /// check). Returns what each part registered, for the composition checks, and the message configuration for Genesis.
    /// </summary>
    public static WorkerRegistrations AddServices(IServiceCollection services, IReadOnlyList<IWorkerPart> parts, AreaConfiguration areas, IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(areas);
        ArgumentNullException.ThrowIfNull(secret);

        var registrations = new List<PartRegistrations>();
        foreach (var part in parts)
        {
            var view = areas.For(part.Area);
            var before = new HashSet<ServiceDescriptor>(services, ReferenceEqualityComparer.Instance);
            IReadOnlyList<ServiceDescriptor> registered = [];
            services.AddWithAreaView(view, s =>
            {
                part.AddServices(s, view, secret);
                registered = [.. s.Where(d => !before.Contains(d))];
            });
            // AddWithAreaView replaces descriptors in place, so the part's descriptors now line up with what it registered.
            var added = services.Where(d => !before.Contains(d)).ToList();
            var rewritten = new Dictionary<ServiceDescriptor, ServiceDescriptor>(ReferenceEqualityComparer.Instance);
            for (var index = 0; index < registered.Count; index++)
            {
                if (!ReferenceEquals(registered[index], added[index]))
                    rewritten[registered[index]] = added[index];
            }

            UseAreaViewForFactories(services, part, view);
            var taken = new Dictionary<ServiceDescriptor, ServiceDescriptor>(ReferenceEqualityComparer.Instance);
            var handlers = QueueRouting.TakeHandlers(services, before, view, taken);
            registrations.Add(new PartRegistrations(part, registered, rewritten, handlers, taken));
        }

        KeepOwnersViews(services, registrations);

        var routed = QueueRouting.NeedsRouters(registrations);
        if (routed)
        {
            QueueRouting.AddRouters(
                services,
                [.. registrations.Select(r => (r.Part, QueueRouting.ConsumedQueues(r.Part, secret), r.Handlers))],
                PartLanes.For(Merge(parts, secret)));
        }
        else
        {
            QueueRouting.RestoreHandlers(services, registrations);
        }

        return new WorkerRegistrations(registrations, routed, CreateMessageConfiguration(parts, secret, partLanes: routed));
    }

    /// <summary>
    /// Domain services that several parts register (each rewritten to read its own area view), by the assembly of the
    /// implementation, and the part whose registration is kept: otherwise the last registration (or, with <c>TryAdd</c>,
    /// the first) would win for every part.
    /// <list type="bullet">
    /// <item><c>Identifier.DomainService</c> (os and logic both call <c>AddApplicationServices</c>):
    /// <c>IProjectManagementService</c>, <c>IProjectRepository</c>, <c>IDomainManagementService</c>,
    /// <c>IServiceManagement</c>, <c>IMigrationService</c>, <c>IPeopleInvitationMessenger</c>. Identifier is os's: its
    /// keys (<c>KbtclIdentifier</c>, <c>IamDomain</c>, <c>RootTenantId</c>, <c>NotificationServiceUrl</c>, the LMT Azure
    /// settings, ...) are read through os's view, as in the old os worker; logic's uses of them get the same instances.</item>
    /// <item><c>Blocks.Notifications</c>: <c>IBuiltInNotificationSender</c>, registered with <c>TryAdd</c> by os, data,
    /// scheduler, mailboxsync and logic ("the one sender" per process, with one in-process throttle). The first part's
    /// (os's) stays; its only key, <c>BuiltInNotification:ThrottleSeconds</c>, is not kept per area, so every view reads
    /// the same value.</item>
    /// <item><c>Storage.DomainService</c>: <c>IPlatformStorageSource</c>, registered by every part that reads storage
    /// configuration (os, data, localization, logic). Its one key, <c>RootTenantId</c>, is read through os's view, as
    /// for Identifier, so a project's platform-managed storage row resolves against the same root tenant in every
    /// part.</item>
    /// </list>
    /// </summary>
    internal static IReadOnlyDictionary<string, string> SharedServiceOwners { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Identifier.DomainService"] = "os",
        ["Blocks.Notifications"] = "os",
        ["Storage.DomainService"] = "os",
    };

    /// <summary>
    /// For each service type that parts of different areas registered with the same implementation and that was
    /// rewritten to read each part's view, keeps only the owning part's registration (<see cref="SharedServiceOwners"/>).
    /// A clash with no owner listed is left as it is; <c>No_service_has_two_implementations_across_parts</c> fails on it.
    /// </summary>
    private static void KeepOwnersViews(IServiceCollection services, IReadOnlyList<PartRegistrations> registrations)
    {
        var clashes = registrations
            .SelectMany(r => r.RewrittenWithView.Select(pair => (r.Part, Registered: pair.Key, Replacement: pair.Value)))
            .GroupBy(x => x.Registered.ServiceType)
            .Where(g => g.Select(x => x.Part.Area).Distinct(StringComparer.Ordinal).Count() > 1);
        foreach (var clash in clashes)
        {
            var assembly = clash.First().Registered.ImplementationType!.Assembly.GetName().Name!;
            if (!SharedServiceOwners.TryGetValue(assembly, out var owner) || !clash.Any(x => x.Part.Module == owner))
                continue;

            foreach (var (_, _, replacement) in clash.Where(x => x.Part.Module != owner))
            {
                services.Remove(replacement);
            }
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
