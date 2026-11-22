namespace Worker.Routing;

/// <summary>
/// Registered first among the hosted services whenever the worker has routers, so it starts before Genesis's message
/// workers: with <see cref="UnavailableSourceQueue"/> the process would take messages off its queues and drop them all.
/// </summary>
public sealed class SourceQueueCheck(ISourceQueue source) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        source is UnavailableSourceQueue ? throw new InvalidOperationException(UnavailableSourceQueue.Message) : Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
