using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Workflow.DomainService.Import;

namespace Logic.Worker.Consumers.Workflow
{
    /// <summary>
    /// Resolves the workflow import's tenant slug reader when the host starts, so a host without its dependencies
    /// (<c>IDbContextProvider</c>, <c>IBlocksSecret</c>, both from Genesis's <c>ConfigureWorker</c>) fails at start, not
    /// at the first import message.
    /// </summary>
    internal sealed class WorkflowImportSlugResolverCheck(IServiceProvider services) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = services.GetRequiredService<IWorkflowImportTenantSlugResolver>();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
