using System.Text.RegularExpressions;
using Blocks.Genesis;
using Identifier.DomainService.PlatformAdmin.Certificates;
using Identifier.DomainService.Shared;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Identifier.DomainService.PlatformAdmin.Tenants
{
    public interface IPlatformTenantService
    {
        /// <summary>
        /// One page of the root database's <c>Tenants</c>, in the requested order (newest first by default), with each tenant's
        /// token certificate expiry. Errors (and no query) for a page or filter out of
        /// range. Authorization is the caller's job (the controller's policy and permission).
        /// </summary>
        Task<GetPlatformTenantsResponse> GetTenantsAsync(GetPlatformTenantsRequest request, CancellationToken cancellationToken = default);
    }

    public sealed class PlatformTenantService : IPlatformTenantService
    {
        internal const string TenantIdField = "TenantId";
        internal const string NameField = "Name";
        internal const string EnvironmentField = "Environment";
        internal const string TenantGroupIdField = "TenantGroupId";
        internal const string IsDisabledField = "IsDisabled";
        internal const string IsRootTenantField = "IsRootTenant";
        internal const string CreatedDateField = "CreatedDate";
        internal const string CreatedByField = "CreatedBy";

        /// <summary>
        /// The only fields read from a tenant document. Everything else (DbConnectionString, TenantSalt,
        /// JwtTokenParameters, ThirdPartyJwtTokenParameters, DBName, ...) is never fetched.
        /// </summary>
        internal static readonly string[] ProjectedFields =
        [
            TenantIdField, NameField, EnvironmentField, TenantGroupIdField, IsDisabledField, IsRootTenantField, CreatedDateField, CreatedByField,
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
                ProjectedFields.Concat(ComputedFields).Select(field => Builders<BsonDocument>.Projection.Include(field))
                    .Append(Builders<BsonDocument>.Projection.Exclude("_id")));

            var totalTask = tenants.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var pageTask = tenants.Aggregate()
                .Match(filter)
                .AppendStage<BsonDocument>(new BsonDocument("$addFields", CertificateFields()))
                .AppendStage<BsonDocument>(new BsonDocument("$addFields", new BsonDocument(_certificateMissingField,
                    new BsonDocument("$cond", new BsonArray { new BsonDocument("$eq", new BsonArray { "$" + CertificateExpiresAtField, BsonNull.Value }), 1, 0 }))))
                .Sort(BuildSort(request))
                .Skip(request.Page * request.PageSize)
                .Limit(request.PageSize)
                .Project(projection)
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

        internal const string CertificateIssuedAtField = "CertificateIssuedAt";
        internal const string CertificateExpiresAtField = "CertificateExpiresAt";
        private const string _certificateMissingField = "CertificateMissing";
        private const long _millisecondsPerDay = 24L * 60 * 60 * 1000;

        /// <summary>Computed in the query from JwtTokenParameters, which itself is never projected.</summary>
        internal static readonly string[] ComputedFields = [CertificateIssuedAtField, CertificateExpiresAtField];

        /// <summary>
        /// CertificateIssuedAt = JwtTokenParameters.IssueDate, CertificateExpiresAt = IssueDate + CertificateValidForNumberOfDays
        /// days; both null unless IssueDate is a date and the days a number.
        /// </summary>
        internal static BsonDocument CertificateFields()
        {
            const string issueDate = "$JwtTokenParameters.IssueDate";
            const string validDays = "$JwtTokenParameters.CertificateValidForNumberOfDays";
            var known = new BsonDocument("$and", new BsonArray
            {
                new BsonDocument("$eq", new BsonArray { new BsonDocument("$type", issueDate), "date" }),
                new BsonDocument("$isNumber", validDays),
            });
            var expiry = new BsonDocument("$add", new BsonArray
            {
                issueDate,
                new BsonDocument("$multiply", new BsonArray { validDays, _millisecondsPerDay }),
            });

            return new BsonDocument
            {
                { CertificateIssuedAtField, new BsonDocument("$cond", new BsonArray { known, issueDate, BsonNull.Value }) },
                { CertificateExpiresAtField, new BsonDocument("$cond", new BsonArray { known, expiry, BsonNull.Value }) },
            };
        }

        internal static SortDefinition<BsonDocument> BuildSort(GetPlatformTenantsRequest request)
        {
            var sort = Builders<BsonDocument>.Sort;
            return request.SortBy switch
            {
                PlatformTenantSort.CertificateExpiry => sort.Combine(
                    // Unknown expiry last in both directions.
                    sort.Ascending(_certificateMissingField),
                    request.Descending ? sort.Descending(CertificateExpiresAtField) : sort.Ascending(CertificateExpiresAtField),
                    sort.Ascending(TenantIdField)),
                _ => sort.Combine(
                    request.Descending ? sort.Descending(CreatedDateField) : sort.Ascending(CreatedDateField),
                    sort.Ascending(TenantIdField)),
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

            if (!Enum.IsDefined(request.SortBy))
            {
                errors[nameof(request.SortBy)] = "SortBy must be CreatedDate or CertificateExpiry.";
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
                filters.Add(builder.Or(builder.Regex(NameField, pattern), builder.Regex(TenantIdField, pattern)));
            }

            var environment = request.Environment?.Trim();
            if (!string.IsNullOrEmpty(environment))
            {
                filters.Add(builder.Eq(EnvironmentField, environment));
            }

            if (request.IsDisabled.HasValue)
            {
                filters.Add(request.IsDisabled.Value
                    ? builder.Eq(IsDisabledField, true)
                    // Documents without the field count as enabled.
                    : builder.Ne(IsDisabledField, true));
            }

            return filters.Count == 0 ? builder.Empty : builder.And(filters);
        }

        internal static PlatformTenantItem ToItem(BsonDocument document) => ToItem(document, DateTime.UtcNow);

        internal static PlatformTenantItem ToItem(BsonDocument document, DateTime now)
        {
            var expiresAt = DateOrNull(document, CertificateExpiresAtField);
            return new PlatformTenantItem
            {
                TenantId = StringOrNull(document, TenantIdField) ?? string.Empty,
                Name = StringOrNull(document, NameField),
                Environment = StringOrNull(document, EnvironmentField),
                TenantGroupId = StringOrNull(document, TenantGroupIdField),
                IsDisabled = document.TryGetValue(IsDisabledField, out var disabled) && disabled.IsBoolean && disabled.AsBoolean,
                IsRootTenant = document.TryGetValue(IsRootTenantField, out var root) && root.IsBoolean && root.AsBoolean,
                Domains = Domains(document),
                CreatedDate = DateOrNull(document, CreatedDateField),
                CreatedBy = StringOrNull(document, CreatedByField),
                CertificateIssuedAt = DateOrNull(document, CertificateIssuedAtField),
                CertificateExpiresAt = expiresAt,
                CertificateDaysRemaining = expiresAt.HasValue ? CertificateExpiry.DaysRemaining(expiresAt.Value, now) : null,
            };
        }

        private static DateTime? DateOrNull(BsonDocument document, string field) =>
            document.TryGetValue(field, out var value) && value.IsValidDateTime ? value.ToUniversalTime() : null;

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
