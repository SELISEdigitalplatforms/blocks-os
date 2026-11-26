using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Services;

public interface ISchemaChangeLogService
{
    /// <summary>
    /// Creates a schema change log entry with the given schema id and change type.
    /// </summary>
    Task<SchemaChangeLog> CreateSchemaChangeLogAsync(string schemaId, SchemaChangeType changeType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a schema change log entry in the given database (a project key), for work that runs outside a
    /// request's tenant context, such as a schema import job. An empty name means the request's database.
    /// </summary>
    Task<SchemaChangeLog> CreateSchemaChangeLogAsync(string schemaId, SchemaChangeType changeType, string databaseName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tells the people who own the schema (creator and last editor, not the actor) that it changed. Best effort:
    /// never throws, so the schema change is never turned into a failure.
    /// </summary>
    Task NotifyChangedAsync(SchemaDefinition schema, SchemaChangeType changeType);

    /// <summary>
    /// Gets all schema change logs where DoesServerAdoptChanges is false.
    /// </summary>
    Task<ServiceResponse<List<SchemaChangeLog>>> GetUnadaptedSchemaChangeLogsAsync(CancellationToken cancellationToken = default);
}
