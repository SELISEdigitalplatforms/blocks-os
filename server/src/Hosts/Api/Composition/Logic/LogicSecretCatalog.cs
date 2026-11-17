using Blocks.Secrets.Catalog;

namespace Api.Composition.Logic;

/// <summary>
/// The query of logic's <c>GET /api/Secret/GetAll</c> (the same three optional fields as the catalog's own request,
/// which is internal to <c>Blocks.Secrets</c> since Task 18).
/// </summary>
public sealed class LogicGetSecretsRequest
{
    /// <summary>Exact (case-insensitive) secret name.</summary>
    public string? Name { get; set; }

    /// <summary>A single tag key the secret must carry.</summary>
    public string? Tag { get; set; }

    /// <summary>Case-insensitive substring match on the secret name.</summary>
    public string? Search { get; set; }
}

/// <summary>The secret catalog for logic's public controller; the answer is the catalog's own response object (same JSON).</summary>
public interface ILogicSecretCatalog
{
    Task<object> GetAllAsync(LogicGetSecretsRequest request, CancellationToken cancellationToken);
}

internal sealed class LogicSecretCatalog(ISecretCatalogService catalog) : ILogicSecretCatalog
{
    public async Task<object> GetAllAsync(LogicGetSecretsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await catalog.GetAllAsync(
            new GetSecretsRequest { Name = request.Name, Tag = request.Tag, Search = request.Search }, cancellationToken).ConfigureAwait(false);
    }
}
