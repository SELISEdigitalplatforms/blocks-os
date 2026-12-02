using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Scans
{
    /// <summary>Code scans waiting to run, off the request.</summary>
    public interface ICodeScanQueue
    {
        /// <summary>Queues the scan; false (and a warning) when the queue is full or stopped, and the scan is dropped.</summary>
        bool Enqueue(CodeScanJob job);
    }

    /// <summary>
    /// In-process queue of code scans, read by one background loop (the service call takes seconds; a save never waits
    /// for it). Best effort: scans still queued when the process stops are lost and keep the status <c>pending</c>
    /// until the editor stops asking.
    /// </summary>
    public sealed class CodeScanQueue(ICodeScanRunner runner, ILogger<CodeScanQueue> logger) : BackgroundService, ICodeScanQueue
    {
        public const int Capacity = 500;

        private readonly Channel<CodeScanJob> _channel = Channel.CreateBounded<CodeScanJob>(
            new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

        public bool Enqueue(CodeScanJob job)
        {
            if (_channel.Writer.TryWrite(job)) return true;
            logger.LogWarning("Code scan queue is full or stopped; the scan of a commit of tenant {TenantId} was dropped", job.TenantId);
            return false;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (var job in _channel.Reader.ReadAllAsync(stoppingToken))
                    await RunAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Shutting down: what is left stays pending.
            }
        }

        private async Task RunAsync(CodeScanJob job, CancellationToken stoppingToken)
        {
            try
            {
                await runner.RunAsync(job, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Only the type: a message could hold file content.
                logger.LogError("Code scan job failed: {ErrorType}", ex.GetType().Name); // NOSONAR S6667 — type only
            }
        }
    }
}
