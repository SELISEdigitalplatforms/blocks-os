using DataGateway.DomainService.Repositories;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DataGateway.DomainService.Services;

public enum DuplicateCheckOutcome
{
    NoDuplicates,
    Duplicates,
    CouldNotCheck,
}

/// <summary>Whether a collection already holds documents a new unique index would refuse (the import review only).</summary>
public interface ISchemaImportDuplicateChecker
{
    Task<DuplicateCheckOutcome> CheckAsync(string collectionName, IReadOnlyList<string> fieldNames, TimeSpan maxTime, string databaseName, CancellationToken cancellationToken = default);
}

/// <summary>
/// One aggregation per index: <c>$group</c> on its fields, <c>count &gt; 1</c>, <c>$limit: 1</c>, cut off by the server
/// after the given time. A timeout or any other failure is <see cref="DuplicateCheckOutcome.CouldNotCheck"/>, so the
/// review never fails on a check.
/// </summary>
public class SchemaImportDuplicateChecker(IDbRepository dbRepository) : ISchemaImportDuplicateChecker
{
    public async Task<DuplicateCheckOutcome> CheckAsync(string collectionName, IReadOnlyList<string> fieldNames, TimeSpan maxTime, string databaseName, CancellationToken cancellationToken = default)
    {
        var key = new BsonDocument();
        for (var i = 0; i < fieldNames.Count; i++)
            key.Add($"f{i}", "$" + fieldNames[i]);
        BsonDocument[] pipeline =
        [
            new("$group", new BsonDocument { { "_id", key }, { "count", new BsonDocument("$sum", 1) } }),
            new("$match", new BsonDocument("count", new BsonDocument("$gt", 1))),
            new("$limit", 1),
        ];

        try
        {
            var duplicate = await dbRepository.AggregateOneAsync(collectionName, pipeline, maxTime, databaseName, cancellationToken);
            return duplicate is null ? DuplicateCheckOutcome.NoDuplicates : DuplicateCheckOutcome.Duplicates;
        }
        catch (Exception ex) when (ex is MongoException or TimeoutException)
        {
            return DuplicateCheckOutcome.CouldNotCheck;
        }
    }
}
