using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;

namespace DataGateway.Rest;

/// <summary>
/// The policy operations a REST operation has its cross-schema access rules resolved for: the same sets GraphQL uses
/// for the same kind of call (<see cref="GatewayPolicyOperations"/>).
/// </summary>
public static class RestPolicyOperations
{
    public static IReadOnlyCollection<PolicyOperation> For(RestOperation operation) => operation switch
    {
        RestOperation.Get or RestOperation.GetById => GatewayPolicyOperations.Read,
        RestOperation.Insert or RestOperation.InsertMany => GatewayPolicyOperations.Insert,
        RestOperation.Update or RestOperation.UpdateMany => GatewayPolicyOperations.Update,
        RestOperation.Upsert => GatewayPolicyOperations.Upsert,
        RestOperation.Delete or RestOperation.DeleteMany => GatewayPolicyOperations.Delete,
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };
}
