using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Lookups;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// The <see cref="IAccessLookupStep"/> of a transport built without one (the host registers
/// <see cref="AccessLookupStep"/>; this covers construction outside the container). A schema without cross-schema
/// access rules goes through unchanged; one with such rules is refused, since its rules can't be resolved.
/// </summary>
public sealed class UnavailableAccessLookupStep : IAccessLookupStep
{
    public static UnavailableAccessLookupStep Instance { get; } = new();

    private UnavailableAccessLookupStep()
    {
    }

    /// <inheritdoc />
    public Task<EntityModel> ResolveAsync(EntityModel entity, IReadOnlyCollection<PolicyOperation> operations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (!AccessLookupPlanner.UsesLookups(entity.Schema))
            return Task.FromResult(entity);
        throw new AccessCheckFailedException(entity.Schema.SchemaName, "No access lookup step is available, so cross-schema access rules can't be resolved.");
    }
}
