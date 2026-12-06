using Blocks.Genesis;
using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;

namespace Logic.Worker.Consumers.Functions
{
    // The service -> OS events of the Tenant Function App (queue blocks_logic_function_service_events). One consumer per
    // message Type; Genesis picks it by the message class name. A failure goes on to Genesis (which logs it, and lets a bus
    // that redelivers deliver the message again); every handler is safe to run twice.

    /// <summary>A deploy or rollback ended: build record, live commit and the lockfile (fetched from the service).</summary>
    public class FunctionDeployFinishedConsumer(IDeployFinishedService deploys) : IConsumer<FunctionDeployFinished>
    {
        public Task Consume(FunctionDeployFinished context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return deploys.HandleAsync(context);
        }
    }

    /// <summary>Pod events, audit events and build records of the service.</summary>
    public class FunctionServiceMonitorConsumer(IFunctionAppMonitorIntakeService monitor) : IConsumer<FunctionServiceMonitor>
    {
        public Task Consume(FunctionServiceMonitor context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return monitor.StoreServiceBatchAsync(context);
        }
    }

    /// <summary>The minute summaries of one pod (the door set the tenant from the verified pod).</summary>
    public class FunctionTenantMinutesConsumer(IFunctionAppMonitorIntakeService monitor) : IConsumer<FunctionTenantMinutes>
    {
        public Task Consume(FunctionTenantMinutes context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return monitor.StoreTenantMinutesAsync(context);
        }
    }
}
