using System.Runtime.CompilerServices;
using DataGateway.DomainService.Gateway;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DataGateway.DomainService.DataSources;

/// <summary>
/// Whether a data source can run all-or-nothing batches (spec §6.5 Topology): one <c>hello</c> on <c>admin</c>, a
/// replica set (<c>setName</c>) or a sharded cluster (<c>isdbgrid</c>) can. The answer is kept with the driver client,
/// so a custom source is asked again when its 15-minute client is replaced and the Blocks database once per process.
/// </summary>
public interface IDataSourceTopologyProbe
{
    /// <summary>
    /// The cached answer for <paramref name="client"/>, or one <c>hello</c> (shared by concurrent callers). A failed
    /// <c>hello</c> throws and caches nothing.
    /// </summary>
    Task<AtomicBatchSupport> GetAsync(IMongoClient client, CancellationToken cancellationToken);

    /// <summary>The source reported a replica set but refused a transaction: remember it as not available.</summary>
    void MarkNotAvailable(IMongoClient client);
}

/// <summary>Singleton. Definite answers only, per client instance (<see cref="ConditionalWeakTable{TKey,TValue}"/>).</summary>
public sealed class DataSourceTopologyProbe : IDataSourceTopologyProbe
{
    private const string AdminDatabase = "admin";
    private const string HelloCommand = "hello";

    private readonly ConditionalWeakTable<IMongoClient, Task<AtomicBatchSupport>> _answers = new();
    private readonly Lock _gate = new();
    private readonly Func<IMongoClient, CancellationToken, Task<BsonDocument>> _hello;

    public DataSourceTopologyProbe()
        : this(RunHelloAsync)
    {
    }

    /// <summary>Test seam: the <c>hello</c> call (to count or fail it).</summary>
    internal DataSourceTopologyProbe(Func<IMongoClient, CancellationToken, Task<BsonDocument>> hello)
    {
        _hello = hello ?? throw new ArgumentNullException(nameof(hello));
    }

    public async Task<AtomicBatchSupport> GetAsync(IMongoClient client, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        Task<AtomicBatchSupport> answer;
        lock (_gate)
        {
            if (!_answers.TryGetValue(client, out answer!))
            {
                // Shared by every caller: never cancelled by one of them; bounded by the client's server selection.
                answer = AskAsync(client);
                _answers.AddOrUpdate(client, answer);
            }
        }

        try
        {
            return await answer.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        // A caller that only stopped waiting (its own token) leaves the shared hello running for the others.
        catch when (answer.IsFaulted || answer.IsCanceled)
        {
            // Not a definite answer: forget it, so the next batch asks again.
            lock (_gate)
            {
                if (_answers.TryGetValue(client, out var current) && ReferenceEquals(current, answer))
                    _answers.Remove(client);
            }
            throw;
        }
    }

    public void MarkNotAvailable(IMongoClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        lock (_gate)
        {
            _answers.AddOrUpdate(client, Task.FromResult(AtomicBatchSupport.NotAvailable));
        }
    }

    /// <summary><c>setName</c> (replica set) or <c>msg: "isdbgrid"</c> (mongos) → available; anything else not.</summary>
    public static AtomicBatchSupport Classify(BsonDocument hello)
    {
        ArgumentNullException.ThrowIfNull(hello);
        var replicaSet = hello.Contains("setName");
        var mongos = hello.TryGetValue("msg", out var msg) && msg.IsString && msg.AsString == "isdbgrid";
        return replicaSet || mongos ? AtomicBatchSupport.Available : AtomicBatchSupport.NotAvailable;
    }

    private async Task<AtomicBatchSupport> AskAsync(IMongoClient client)
    {
        // Yield first so the lock above is never held while the command runs.
        await Task.Yield();
        var hello = await _hello(client, CancellationToken.None).ConfigureAwait(false);
        return Classify(hello);
    }

    private static Task<BsonDocument> RunHelloAsync(IMongoClient client, CancellationToken cancellationToken) =>
        client.GetDatabase(AdminDatabase).RunCommandAsync<BsonDocument>(new BsonDocument(HelloCommand, 1), cancellationToken: cancellationToken);
}
