using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Blocks.Hosting.Workers;

/// <summary>
/// What a worker host's <c>Program</c> exposes so tests can build the host without running it
/// (no vault, no secret bootstrap): <c>WorkerHostFactory.BuildFor&lt;TProgram&gt;()</c> in Workers.Tests.
/// </summary>
public interface IWorkerHost
{
    /// <summary>The Genesis service name (logs, health-ping rows): unchanged from the old service.</summary>
    static abstract string ServiceName { get; }

    /// <summary>The message configuration (queues and topics) the host hands to Genesis.</summary>
    static abstract MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret);

    /// <summary>
    /// The generic host, configured but not built or started. <paramref name="workerSetup"/> replaces Genesis
    /// <c>ApplicationConfigurations.ConfigureWorker</c> (which connects to the broker and registers process-wide
    /// BSON serializers): <c>null</c> in production, a recorder in tests.
    /// </summary>
    static abstract IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null);
}
