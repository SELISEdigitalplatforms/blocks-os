using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// The policy operations each kind of gateway call has its cross-schema access rules resolved for
/// (<see cref="IAccessLookupStep"/>), one set per kind, shared by GraphQL and REST so both resolve the same rules for
/// the same call. A set must cover every operation whose policies the call evaluates: a lookup rule of an operation
/// left out reaches evaluation unresolved and the request is refused (fails closed), never answered without it.
/// <list type="bullet">
/// <item>Read: the query's row check, read filter, read projection and row masking; REST's column-rule guard.</item>
/// <item>Insert / insert many: the WRITE row check, column-rule guard and input restriction.</item>
/// <item>Update / update many: the EDIT row check, row filter, column-rule guard and input restriction; READ for a
/// bulk update bounded by the read rules and REST's column-rule guard on its <c>where</c>.</item>
/// <item>Upsert: an insert or an update, decided after the access checks.</item>
/// <item>Delete / delete many: the DELETE row check and row filter; READ as for an update.</item>
/// </list>
/// </summary>
public static class GatewayPolicyOperations
{
    public static readonly IReadOnlyCollection<PolicyOperation> Read = [PolicyOperation.READ];

    public static readonly IReadOnlyCollection<PolicyOperation> Insert = [PolicyOperation.WRITE];

    public static readonly IReadOnlyCollection<PolicyOperation> Update = [PolicyOperation.EDIT, PolicyOperation.READ];

    public static readonly IReadOnlyCollection<PolicyOperation> Upsert = [PolicyOperation.WRITE, PolicyOperation.EDIT, PolicyOperation.READ];

    public static readonly IReadOnlyCollection<PolicyOperation> Delete = [PolicyOperation.DELETE, PolicyOperation.READ];
}
