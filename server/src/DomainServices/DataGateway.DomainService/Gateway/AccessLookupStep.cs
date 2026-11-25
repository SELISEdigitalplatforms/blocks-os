using System.Collections.Concurrent;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using Blocks.Genesis.Entities.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// Resolves an entity's cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) for one request, before any access check
/// reads its policies. Each transport calls it once per engine call, with the policy operations that call checks.
/// </summary>
public interface IAccessLookupStep
{
    /// <summary>
    /// <paramref name="entity"/> itself when its schema has no lookup rule (no query, nothing allocated); otherwise the
    /// entity with a per-request copy of its schema whose lookup rules for <paramref name="operations"/> carry their
    /// answers. The cached schema is never modified.
    /// </summary>
    Task<EntityModel> ResolveAsync(EntityModel entity, IReadOnlyCollection<PolicyOperation> operations, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IAccessLookupStep"/> on Genesis <see cref="AccessLookupResolver"/>, with the gateway's own runner
/// (<see cref="GatewayAccessLookupRunner"/>: custom data sources, system entities in the default database) rather than
/// the Genesis runner registered for <c>DataAccessResolver</c>.
/// <list type="bullet">
/// <item>Targets: the entity's <see cref="EntityModel.LookupTargets"/>; when the transport built none, the rules are
/// checked against the schema itself only, so a rule looking into another schema never matches (fails closed).</item>
/// <item>Memo: per HTTP request (<see cref="HttpContext.Items"/>), by schema id and the set of operations, so several
/// calls on the same schema in one request (GraphQL root fields) share one resolution and see the same answer. Without
/// an HTTP request, or for a schema without an id, every call resolves.</item>
/// <item>A failed lookup fails the call: the request is refused, never answered without the rule. The memo keeps the
/// failed resolution, so later calls on the same schema and operations in that request fail too.</item>
/// </list>
/// </summary>
public sealed class AccessLookupStep : IAccessLookupStep
{
    /// <summary>The <see cref="HttpContext.Items"/> key of the request's memo; private, so nothing else can read or replace it.</summary>
    private static readonly object _memoItemKey = new();

    private readonly AccessLookupResolver _resolver;
    private readonly IAccessPrincipalAccessor _principals;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public AccessLookupStep(
        GatewayAccessLookupRunner runner,
        IAccessPrincipalAccessor principals,
        IHttpContextAccessor httpContextAccessor,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _principals = principals ?? throw new ArgumentNullException(nameof(principals));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _resolver = new AccessLookupResolver(runner, loggerFactory.CreateLogger<AccessLookupResolver>());
    }

    private readonly record struct MemoKey(string SchemaId, string Operations);

    /// <inheritdoc />
    public async Task<EntityModel> ResolveAsync(EntityModel entity, IReadOnlyCollection<PolicyOperation> operations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(operations);

        var schema = entity.Schema;
        if (!AccessLookupPlanner.UsesLookups(schema))
            return entity;

        var memo = string.IsNullOrEmpty(schema.ItemId) ? null : RequestMemo();
        var resolving = memo is null
            ? Resolve(entity, operations, cancellationToken)
            : memo.GetOrAdd(
                new MemoKey(schema.ItemId, string.Join(',', operations.Distinct().Order())),
                _ => new Lazy<Task<SchemaDefinitionExtended>>(() => Resolve(entity, operations, cancellationToken))).Value;

        var resolved = await resolving.ConfigureAwait(false);
        return ReferenceEquals(resolved, schema) ? entity : entity with { Schema = resolved };
    }

    private Task<SchemaDefinitionExtended> Resolve(EntityModel entity, IReadOnlyCollection<PolicyOperation> operations, CancellationToken cancellationToken)
    {
        var targets = entity.LookupTargets ?? AccessLookupTargets.Build(entity.Schema, [entity.Schema]);
        return _resolver.ResolveAsync(entity.Schema, _principals.Current, operations, targets, cancellationToken);
    }

    /// <summary>The current request's memo, created on first use; null outside an HTTP request.</summary>
    private ConcurrentDictionary<MemoKey, Lazy<Task<SchemaDefinitionExtended>>>? RequestMemo()
    {
        var items = _httpContextAccessor.HttpContext?.Items;
        if (items is null)
            return null;
        // GraphQL may run a request's root fields concurrently.
        lock (items)
        {
            if (items.TryGetValue(_memoItemKey, out var existing) && existing is ConcurrentDictionary<MemoKey, Lazy<Task<SchemaDefinitionExtended>>> memo)
                return memo;
            memo = new ConcurrentDictionary<MemoKey, Lazy<Task<SchemaDefinitionExtended>>>();
            items[_memoItemKey] = memo;
            return memo;
        }
    }
}
