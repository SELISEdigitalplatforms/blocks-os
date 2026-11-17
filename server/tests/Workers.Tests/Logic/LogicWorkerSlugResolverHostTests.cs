using Blocks.Genesis;
using FluentAssertions;
using Logic.Worker.Consumers.Workflow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Workflow.DomainService.Import;

namespace Workers.Tests.LogicHost;

/// <summary>
/// The built Logic.Worker host resolves the workflow import's tenant slug with the real
/// <see cref="ProjectTenantSlugResolver"/> (old logic resolved the slug). The database provider and the secret come from
/// Genesis's <c>ConfigureWorker</c> in a real host; without them the host fails to resolve the slug reader instead of
/// silently using <see cref="NullWorkflowImportTenantSlugResolver"/>.
/// </summary>
public sealed class LogicWorkerSlugResolverHostTests
{
    private static ServiceCollection HostRegistrations(BuiltWorkerHost built)
    {
        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        return services;
    }

    [Fact]
    public void The_built_host_resolves_the_real_ProjectTenantSlugResolver()
    {
        using var built = WorkerHostFactory.BuildFor<Logic.Worker.Program>();
        var services = HostRegistrations(built);
        // What Genesis ConfigureWorker registers in a real host.
        services.AddSingleton<IBlocksSecret>(built.Secret);
        services.AddSingleton(Mock.Of<IDbContextProvider>());

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IWorkflowImportTenantSlugResolver>().Should().BeOfType<ProjectTenantSlugResolver>();
    }

    [Fact]
    public void Without_the_database_provider_the_slug_reader_fails_instead_of_falling_back_to_Null()
    {
        using var built = WorkerHostFactory.BuildFor<Logic.Worker.Program>();
        var services = HostRegistrations(built);
        services.AddSingleton<IBlocksSecret>(built.Secret);

        using var provider = services.BuildServiceProvider();
        var resolve = () => provider.GetRequiredService<IWorkflowImportTenantSlugResolver>();

        resolve.Should().Throw<InvalidOperationException>().WithMessage("*IDbContextProvider*");
    }
}
