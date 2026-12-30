using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// Runs one transfer job per message in a worker part (story #258). <typeparamref name="TPart"/> only names the part, so
/// each part that binds its own job queue has its own consumer type and the composed worker routes by queue. Holds only
/// the scope factory: each message gets its own scope and the scoped <see cref="DataTransferJobRunner"/> in it.
/// </summary>
public sealed class TransferJobConsumer<TPart>(IServiceScopeFactory scopeFactory) : IConsumer<DataTransferJobMessage>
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
