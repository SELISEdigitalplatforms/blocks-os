using Blocks.Genesis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Hosting.Workers;

/// <summary>
/// One worker's share of a composed worker process: its messaging (queues, topics) and its services, so several
/// workers can run in one host. <see cref="Module"/> is a <c>Worker:Modules</c> name.
/// </summary>
public interface IWorkerPart
{
    /// <summary>The <c>Worker:Modules</c> name that switches this part on (for example <c>lmt-managedservice</c>).</summary>
    string Module { get; }

    /// <summary>The <see cref="Routing.Areas"/> constant whose configuration view the part's services read.</summary>
    string Area { get; }

    /// <summary>The queues and topics the part binds.</summary>
    MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret);

    /// <summary>Registers the part's services (consumers, hosted services, domain services).</summary>
    void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret);

    /// <summary>Queues the part only declares (another part or process consumes them).</summary>
    IReadOnlySet<string> DeclareOnlyQueues { get; }
}
