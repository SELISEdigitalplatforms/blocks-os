using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;

namespace Logic.Worker.Consumers.DataTransfer;

/// <summary>
/// Runs one data transfer job per message (story #258). The heavy-job gate makes this a singleton, so it holds only the
/// scope factory: each message gets its own scope, and the scoped <see cref="DataTransferJobRunner"/> in it.
/// </summary>
internal sealed class DataTransferJobConsumer(IServiceScopeFactory scopeFactory) : IConsumer<DataTransferJobMessage>
{
    public async Task Consume(DataTransferJobMessage context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var runner = scope.ServiceProvider.GetRequiredService<DataTransferJobRunner>();
            await runner.RunAsync(context.JobId, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
