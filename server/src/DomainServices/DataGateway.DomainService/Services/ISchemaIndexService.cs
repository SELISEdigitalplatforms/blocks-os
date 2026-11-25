using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;

namespace DataGateway.DomainService.Services;

public interface ISchemaIndexService
{
    Task<ServiceResponse<ActionResponse>> CreateIndexAsync(CreateSchemaIndexRequest request);
    Task<ServiceResponse<SchemaIndexListResponse>> GetIndexesAsync(string schemaDefinitionItemId);
    Task<ServiceResponse<ActionResponse>> DeleteIndexAsync(string itemId);

    // The same operations in the given database (a project key), for work that runs outside a request's tenant
    // context such as a schema import job. With notify false no data-schema-changed notification is sent; the
    // schema change log is still written.
    Task<ServiceResponse<ActionResponse>> CreateIndexAsync(CreateSchemaIndexRequest request, string databaseName, bool notify);
    Task<ServiceResponse<SchemaIndexListResponse>> GetIndexesAsync(string schemaDefinitionItemId, string databaseName);
    Task<ServiceResponse<ActionResponse>> DeleteIndexAsync(string itemId, string databaseName, bool notify);
}
