using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// Writes one export file to <see cref="TransferExportContext.Output"/> (a temp file S2 owns). The file may be empty.
/// Throws <see cref="DataTransferException"/> for its own checks; never uploads, notifies or changes the row.
/// </summary>
public interface ITransferExportHandler
{
    /// <summary>One of <see cref="TransferAreas"/>.</summary>
    string Area { get; }

    Task<TransferExportOutcome> RunAsync(TransferExportContext context, CancellationToken ct);
}

public sealed record TransferExportContext(string JobId, string Area, JsonObject Parameters, long? RequestedCount, Stream Output);

public sealed record TransferExportOutcome(string FileName, string ContentType, long ItemCount);

/// <summary>
/// Validates everything again and creates the items. One result row per item; a single-row failure is a failed row,
/// never an exception. Throws only for a job-level failure.
/// </summary>
public interface ITransferImportHandler
{
    string Area { get; }

    Task<ImportResult> ApplyAsync(TransferImportContext context, CancellationToken ct);
}

/// <summary>
/// The stored file as the job read it (items at the current version), the user's choices, and whether id keys may
/// match (<see cref="IDataTransferHelper.IsSamePlace"/>).
/// </summary>
public sealed record TransferImportContext(string JobId, string Area, string Format, IReadOnlyList<JsonObject> Items,
    IReadOnlyList<MaskedValue> MaskedValues, int SourceVersion, IReadOnlyList<ImportRowChoice> Rows, bool SamePlace);

/// <summary>Picks the one handler of an area and kind from a scope; checks at startup that there is at most one.</summary>
[SuppressMessage("Performance", "CA1822", Justification = "An injected singleton, so callers can be tested with their own registry.")]
public sealed class TransferHandlerRegistry
{
    public object? Resolve(IServiceProvider scope, string area, string kind)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return kind switch
        {
            TransferKinds.Export => scope.GetServices<ITransferExportHandler>().FirstOrDefault(h => h.Area == area),
            TransferKinds.Import => scope.GetServices<ITransferImportHandler>().FirstOrDefault(h => h.Area == area),
            _ => null,
        };
    }

    /// <summary>Throws <see cref="InvalidOperationException"/> when an area has two handlers of one kind.</summary>
    public void Validate(IServiceProvider scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Check(TransferKinds.Export, scope.GetServices<ITransferExportHandler>().Select(h => h.Area));
        Check(TransferKinds.Import, scope.GetServices<ITransferImportHandler>().Select(h => h.Area));
    }

    private static void Check(string kind, IEnumerable<string> areas)
    {
        var duplicate = areas.GroupBy(a => a, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"More than one {kind} handler is registered for area '{duplicate.Key}'.");
        }
    }
}

/// <summary>Runs <see cref="TransferHandlerRegistry.Validate"/> when the host starts.</summary>
internal sealed class TransferHandlerStartupCheck(IServiceScopeFactory scopeFactory, TransferHandlerRegistry registry) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        registry.Validate(scope.ServiceProvider);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static class TransferHandlerServiceCollectionExtensions
{
    /// <summary>Registers a scoped export handler. One per area; a duplicate fails at startup.</summary>
    public static IServiceCollection AddTransferExportHandler<THandler>(this IServiceCollection services)
        where THandler : class, ITransferExportHandler
    {
        services.AddScoped<ITransferExportHandler, THandler>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, TransferHandlerStartupCheck>());
        return services;
    }

    /// <summary>Registers a scoped import handler. One per area; a duplicate fails at startup.</summary>
    public static IServiceCollection AddTransferImportHandler<THandler>(this IServiceCollection services)
        where THandler : class, ITransferImportHandler
    {
        services.AddScoped<ITransferImportHandler, THandler>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, TransferHandlerStartupCheck>());
        return services;
    }
}
