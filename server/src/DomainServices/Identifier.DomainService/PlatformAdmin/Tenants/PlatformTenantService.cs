using System.Text.RegularExpressions;
using Blocks.Genesis;
using Identifier.DomainService.Shared;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Identifier.DomainService.PlatformAdmin.Tenants
{
    public interface IPlatformTenantService
    {
        /// <summary>
        /// One page of the root database's <c>Tenants</c>, newest first. Errors (and no query) for a page or filter out of
        /// range. Authorization is the caller's job (the controller's policy and permission).
        /// </summary>
        Task<GetPlatformTenantsResponse> GetTenantsAsync(GetPlatformTenantsRequest request, CancellationToken cancellationToken = default);
    }

    public sealed class PlatformTenantService : IPlatformTenantService
    {
        /// <summary>
        /// The only fields read from a tenant document. Everything else (DbConnectionString, TenantSalt,
        /// JwtTokenParameters, ThirdPartyJwtTokenParameters, DBName, ...) is never fetched.
        /// </summary>
        internal static readonly string[] ProjectedFields =
        [
            "TenantId", "Name", "Environment", "TenantGroupId", "IsDisabled", "IsRootTenant", "CreatedDate", "CreatedBy",
            "Applications.Domain",
        ];

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;

        public PlatformTenantService(IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
        }

        public async Task<GetPlatformTenantsResponse> GetTenantsAsync(GetPlatformTenantsRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var errors = Validate(request);
            if (errors.Count > 0)
            {
                return new GetPlatformTenantsResponse { IsSuccess = false, Errors = errors, Page = request.Page, PageSize = request.PageSize };
            }

            var tenants = _dbContextProvider
                .GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName)
                .GetCollection<BsonDocument>(IdentifierConstants.TenantCollectionName);

            var filter = BuildFilter(request);
            var projection = Builders<BsonDocument>.Projection.Combine(
                ProjectedFields.Select(field => Builders<BsonDocument>.Projection.Include(field))
                    .Append(Builders<BsonDocument>.Projection.Exclude("_id")));
            var sort = Builders<BsonDocument>.Sort.Descending("CreatedDate").Ascending("TenantId");

            var totalTask = tenants.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var pageTask = tenants.Find(filter)
                .Project(projection)
                .Sort(sort)
                .Skip(request.Page * request.PageSize)
                .Limit(request.PageSize)
                .ToListAsync(cancellationToken);
            var total = await totalTask.ConfigureAwait(false);
            var page = await pageTask.ConfigureAwait(false);

            return new GetPlatformTenantsResponse
            {
                IsSuccess = true,
                Tenants = page.Select(ToItem).ToList(),
                TotalCount = total,
                Page = request.Page,
                PageSize = request.PageSize,
            };
        }

        internal static Dictionary<string, string> Validate(GetPlatformTenantsRequest request)
        {
            var errors = new Dictionary<string, string>();
            if (request.Page < 0)
            {
                errors[nameof(request.Page)] = "Page must be 0 or more.";
            }

            if (request.PageSize < 1 || request.PageSize > GetPlatformTenantsRequest.MaxPageSize)
            {
                errors[nameof(request.PageSize)] = $"PageSize must be between 1 and {GetPlatformTenantsRequest.MaxPageSize}.";
            }

            if (request.Search?.Length > GetPlatformTenantsRequest.MaxSearchLength)
            {
                errors[nameof(request.Search)] = $"Search must be at most {GetPlatformTenantsRequest.MaxSearchLength} characters.";
            }

            if (request.Environment?.Length > GetPlatformTenantsRequest.MaxEnvironmentLength)
            {
                errors[nameof(request.Environment)] = $"Environment must be at most {GetPlatformTenantsRequest.MaxEnvironmentLength} characters.";
            }

            // Skip is Page * PageSize; keep it far from int overflow.
            if (errors.Count == 0 && (long)request.Page * request.PageSize > int.MaxValue)
            {
                errors[nameof(request.Page)] = "Page is out of range.";
            }

            return errors;
        }

        internal static FilterDefinition<BsonDocument> BuildFilter(GetPlatformTenantsRequest request)
        {
            var builder = Builders<BsonDocument>.Filter;
            var filters = new List<FilterDefinition<BsonDocument>>();

            var search = request.Search?.Trim();
            if (!string.IsNullOrEmpty(search))
            {
                // Escaped: the text is matched literally, never as a pattern.
                var pattern = new BsonRegularExpression(Regex.Escape(search), "i");
                filters.Add(builder.Or(builder.Regex("Name", pattern), builder.Regex("TenantId", pattern)));
            }

            var environment = request.Environment?.Trim();
            if (!string.IsNullOrEmpty(environment))
            {
                filters.Add(builder.Eq("Environment", environment));
            }

            if (request.IsDisabled.HasValue)
            {
                filters.Add(request.IsDisabled.Value
                    ? builder.Eq("IsDisabled", true)
                    // Documents without the field count as enabled.
                    : builder.Ne("IsDisabled", true));
            }

            return filters.Count == 0 ? builder.Empty : builder.And(filters);
        }

        internal static PlatformTenantItem ToItem(BsonDocument document)
        {
            return new PlatformTenantItem
            {
                TenantId = StringOrNull(document, "TenantId") ?? string.Empty,
                Name = StringOrNull(document, "Name"),
                Environment = StringOrNull(document, "Environment"),
                TenantGroupId = StringOrNull(document, "TenantGroupId"),
                IsDisabled = document.TryGetValue("IsDisabled", out var disabled) && disabled.IsBoolean && disabled.AsBoolean,
                IsRootTenant = document.TryGetValue("IsRootTenant", out var root) && root.IsBoolean && root.AsBoolean,
                Domains = Domains(document),
                CreatedDate = document.TryGetValue("CreatedDate", out var created) && created.IsValidDateTime
                    ? created.ToUniversalTime()
                    : null,
                CreatedBy = StringOrNull(document, "CreatedBy"),
            };
        }

        private static string? StringOrNull(BsonDocument document, string field) =>
            document.TryGetValue(field, out var value) && value.IsString ? value.AsString : null;

        private static List<string> Domains(BsonDocument document)
        {
            if (!document.TryGetValue("Applications", out var applications) || !applications.IsBsonArray)
            {
                return [];
            }

            return applications.AsBsonArray
                .OfType<BsonDocument>()
                .Select(application => StringOrNull(application, "Domain"))
                .Where(domain => !string.IsNullOrWhiteSpace(domain))
                .Select(domain => domain!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
