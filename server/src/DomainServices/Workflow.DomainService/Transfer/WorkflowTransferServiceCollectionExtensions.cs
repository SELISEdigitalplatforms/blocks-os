using Blocks.DataTransfer.Areas;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Workflow.DomainService.Transfer
{
    public static class WorkflowTransferServiceCollectionExtensions
    {
        /// <summary>
        /// The workflow export and import services (spec #284), scoped as S1's helper is: the export request, the import
        /// area and its preview, and the field rules the apply job shares. The host registers the
        /// <see cref="IWorkflowImportTargetReader"/> adapter, and the Worker the two S2 handlers. Calling it again changes nothing.
        /// </summary>
        public static IServiceCollection AddWorkflowTransfer(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.TryAddScoped<WorkflowExportService>();
            services.AddTransferArea<WorkflowTransferArea>();
            services.AddTransferImportPreviewer<WorkflowImportPreviewService>();
            services.TryAddScoped<WorkflowImportFieldRules>();
            services.TryAddScoped<WorkflowImportMatcher>();
            services.TryAddSingleton(TimeProvider.System);
            return services;
        }
    }
}
