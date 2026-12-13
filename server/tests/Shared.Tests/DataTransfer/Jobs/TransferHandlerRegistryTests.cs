using Blocks.DataTransfer.Jobs;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Shared.Tests.DataTransfer.Jobs;

public sealed class TransferHandlerRegistryTests
{
    private sealed class SchedulerExport() : ITransferExportHandler
    {
        public string Area => TransferAreas.Scheduler;
        public Task<TransferExportOutcome> RunAsync(TransferExportContext context, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class SchedulerExportAgain() : ITransferExportHandler
    {
        public string Area => TransferAreas.Scheduler;
        public Task<TransferExportOutcome> RunAsync(TransferExportContext context, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class WorkflowImport() : ITransferImportHandler
    {
        public string Area => TransferAreas.Workflow;
        public Task<Blocks.DataTransfer.Contracts.ImportResult> ApplyAsync(TransferImportContext context, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public void Resolve_picks_the_one_handler_of_an_area_and_kind()
    {
        var services = new ServiceCollection().AddDataTransferJobs()
            .AddTransferExportHandler<SchedulerExport>()
            .AddTransferImportHandler<WorkflowImport>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = provider.GetRequiredService<TransferHandlerRegistry>();

        registry.Resolve(scope.ServiceProvider, TransferAreas.Scheduler, TransferKinds.Export).Should().BeOfType<SchedulerExport>();
        registry.Resolve(scope.ServiceProvider, TransferAreas.Workflow, TransferKinds.Import).Should().BeOfType<WorkflowImport>();
        registry.Resolve(scope.ServiceProvider, TransferAreas.Workflow, TransferKinds.Export).Should().BeNull();
        registry.Resolve(scope.ServiceProvider, TransferAreas.Scheduler, "other").Should().BeNull();
    }

    [Fact]
    public async Task Two_handlers_for_one_area_and_kind_fail_at_startup()
    {
        var services = new ServiceCollection().AddDataTransferJobs()
            .AddTransferExportHandler<SchedulerExport>()
            .AddTransferExportHandler<SchedulerExportAgain>();
        using var provider = services.BuildServiceProvider();
        var checks = provider.GetServices<IHostedService>().ToList();

        checks.Should().ContainSingle("the startup check is registered once");
        var act = () => checks[0].StartAsync(default);
        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*export*scheduler*");
    }

    [Fact]
    public void AddDataTransferJobs_twice_registers_each_service_once()
    {
        var services = new ServiceCollection().AddDataTransferJobs().AddDataTransferJobs();

        services.Count(d => d.ServiceType == typeof(IDataTransferJobService)).Should().Be(1);
        services.Single(d => d.ServiceType == typeof(TransferHandlerRegistry)).Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Single(d => d.ServiceType == typeof(DataTransferJobRunner)).Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Single(d => d.ServiceType == typeof(IDataTransferJobStore)).Lifetime.Should().Be(ServiceLifetime.Scoped);
    }
}
