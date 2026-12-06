using System.Security.Cryptography.X509Certificates;
using Blocks.Genesis;
using Identifier.DomainService.Certificate;
using Identifier.DomainService.Projects;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Identifier.DomainService.PlatformAdmin.Certificates
{
    public sealed class RenewTenantCertificateRequest
    {
        public const int MaxTenantIdLength = 100;

        public string TenantId { get; set; } = string.Empty;
    }

    public sealed class RenewTenantCertificateResponse : BaseResponse
    {
        public string TenantId { get; set; } = string.Empty;
        public DateTime? CertificateIssuedAt { get; set; }
        public DateTime? CertificateExpiresAt { get; set; }
        public int? CertificateDaysRemaining { get; set; }
    }

    public interface ITenantCertificateRenewalService
    {
        /// <summary>
        /// Gives a tenant a new token signing certificate, made and stored the way project provisioning does it, and
        /// makes every service drop the old one. Tokens signed with the old key stop validating; clients get new ones on
        /// their next refresh. Authorization is the caller's job (the controller's policy and permission).
        /// </summary>
        Task<RenewTenantCertificateResponse> RenewAsync(RenewTenantCertificateRequest request, CancellationToken cancellationToken = default);
    }

    public sealed partial class TenantCertificateRenewalService : ITenantCertificateRenewalService
    {
        /// <summary>Same key Genesis, IAM and provisioning use for a tenant's cached public certificate.</summary>
        internal const string PublicCertificateCachePrefix = "tetocertpublic::";
        internal const string RenewalLockPrefix = "platform-admin::certificate-renewal::";
        private const string _upsertAction = "upsert";
        private static readonly TimeSpan _renewalLockLifetime = TimeSpan.FromMinutes(5);

        private readonly IProjectRepository _projectRepository;
        private readonly IProjectManagementService _projectManagementService;
        private readonly ICertificateManager _certificateManager;
        private readonly ITenants _tenants;
        private readonly ICacheClient _cacheClient;
        private readonly ILogger<TenantCertificateRenewalService> _logger;

        public TenantCertificateRenewalService(
            IProjectRepository projectRepository,
            IProjectManagementService projectManagementService,
            ICertificateManager certificateManager,
            ITenants tenants,
            ICacheClient cacheClient,
            ILogger<TenantCertificateRenewalService> logger)
        {
            _projectRepository = projectRepository;
            _projectManagementService = projectManagementService;
            _certificateManager = certificateManager;
            _tenants = tenants;
            _cacheClient = cacheClient;
            _logger = logger;
        }

        public async Task<RenewTenantCertificateResponse> RenewAsync(RenewTenantCertificateRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var tenantId = request.TenantId?.Trim() ?? string.Empty;

            if (tenantId.Length == 0 || tenantId.Length > RenewTenantCertificateRequest.MaxTenantIdLength)
            {
                return Failure(tenantId, nameof(request.TenantId), "TenantId is required (at most 100 characters).");
            }

            var tenant = await _projectRepository.GetByTenantIdAsync(tenantId).ConfigureAwait(false);
            var parameters = tenant?.JwtTokenParameters;
            if (tenant is null || parameters is null)
            {
                return Failure(tenantId, nameof(request.TenantId), "Tenant not found.");
            }

            if (string.IsNullOrWhiteSpace(parameters.PrivateCertificatePassword) || parameters.CertificateValidForNumberOfDays <= 0)
            {
                return Failure(tenantId, nameof(request.TenantId), "The tenant has no token certificate settings to renew.");
            }

            // IAM reads a file-system key from its own disk, which this service cannot write.
            if (parameters.CertificateStorageType is not (CertificateStorageType.Azure or CertificateStorageType.Mongodb))
            {
                return Failure(tenantId, nameof(request.TenantId), $"Renewing a certificate stored in {parameters.CertificateStorageType} is not supported.");
            }

            // One renewal per tenant at a time: two would race on the key IAM signs with and the path Genesis checks with.
            var cache = _cacheClient.CacheDatabase();
            var lockKey = RenewalLockPrefix + tenantId;
            var userId = BlocksContext.GetContext()?.UserId;
            if (!await cache.StringSetAsync(lockKey, userId ?? string.Empty, _renewalLockLifetime, When.NotExists).ConfigureAwait(false))
            {
                return Failure(tenantId, nameof(request.TenantId), "A renewal of this tenant's certificate is already running.");
            }

            try
            {
                var issuedAt = DateTime.UtcNow;
                (X509Certificate2 publicCertificate, X509Certificate2 privateCertificate) = _certificateManager.GenerateCertificates(parameters);
                using (publicCertificate)
                using (privateCertificate)
                {
                    // The public certificate goes to a new file first: until the tenant points at it, nothing reads it,
                    // so a failure here changes nothing.
                    var publicCertificatePath = await _projectManagementService.UploadPublicCertificateAsync(publicCertificate, tenant).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(publicCertificatePath))
                    {
                        return Failure(tenantId, nameof(request.TenantId), "The public certificate could not be uploaded.");
                    }

                    // From here IAM may sign with the new key; the tenant is pointed at the new public certificate right after.
                    var privateCertificateName = _certificateManager.GeneratePrivateCertificateName(tenant.TenantId, tenant.ItemId);
                    await StorePrivateCertificateAsync(parameters, privateCertificate, privateCertificateName, userId).ConfigureAwait(false);

                    await _projectRepository.SetRenewedCertificateAsync(tenant.ItemId, publicCertificatePath, issuedAt).ConfigureAwait(false);

                    var stored = await _projectRepository.GetByIdAsync(tenant.ItemId).ConfigureAwait(false);
                    if (stored is not null)
                    {
                        await _tenants.UpdateTenantVersionAsync(new TenantCacheUpdateMessage
                        {
                            Action = _upsertAction,
                            TenantId = stored.TenantId,
                            Tenant = stored
                        }).ConfigureAwait(false);
                    }

                    // Both cached halves go together, so signer and validators move to the new pair at the same time.
                    await _cacheClient.RemoveKeyAsync(PublicCertificateCachePrefix + tenant.TenantId).ConfigureAwait(false);
                    await _cacheClient.RemoveKeyAsync(privateCertificateName).ConfigureAwait(false);

                    var expiresAt = CertificateExpiry.ExpiresAt(issuedAt, parameters.CertificateValidForNumberOfDays);
                    LogRenewed(_logger, tenant.TenantId, userId, expiresAt);

                    return new RenewTenantCertificateResponse
                    {
                        IsSuccess = true,
                        TenantId = tenant.TenantId,
                        CertificateIssuedAt = issuedAt,
                        CertificateExpiresAt = expiresAt,
                        CertificateDaysRemaining = CertificateExpiry.DaysRemaining(expiresAt, DateTime.UtcNow),
                    };
                }
            }
            finally
            {
                await cache.KeyDeleteAsync(lockKey).ConfigureAwait(false);
            }
        }

        private async Task StorePrivateCertificateAsync(JwtTokenParameters parameters, X509Certificate2 privateCertificate, string name, string? userId)
        {
            if (parameters.CertificateStorageType == CertificateStorageType.Azure)
            {
                // A new version of the same secret; IAM reads the latest.
                await _certificateManager.UploadPrivateCertificateAsync(CertificateStorageType.Azure, privateCertificate, parameters.PrivateCertificatePassword, name).ConfigureAwait(false);
                return;
            }

            // Provisioning's MongoDB storage adds a row; a renewal must replace it, or IAM may keep finding the old one.
            var pfx = privateCertificate.Export(X509ContentType.Pkcs12, parameters.PrivateCertificatePassword);
            await _projectRepository.ReplaceTenantCertificateAsync(name, Convert.ToBase64String(pfx), userId).ConfigureAwait(false);
        }

        private static RenewTenantCertificateResponse Failure(string tenantId, string field, string message) => new()
        {
            IsSuccess = false,
            TenantId = tenantId,
            Errors = new Dictionary<string, string> { [field] = message },
        };

        [LoggerMessage(Level = LogLevel.Warning, Message = "Platform admin renewed the token certificate of tenant {TenantId} (by {UserId}); new expiry {ExpiresAt:o}")]
        private static partial void LogRenewed(ILogger logger, string tenantId, string? userId, DateTime expiresAt);
    }

    /// <summary>
    /// A tenant certificate's expiry, as everything else counts it: <c>IssueDate</c> plus
    /// <c>CertificateValidForNumberOfDays</c> (IAM's key cache lifetime uses the same sum).
    /// </summary>
    public static class CertificateExpiry
    {
        public static DateTime ExpiresAt(DateTime issuedAt, int validForDays) =>
            DateTime.SpecifyKind(issuedAt, DateTimeKind.Utc).AddDays(validForDays);

        /// <summary>Whole calendar days (UTC) from <paramref name="now"/> to the expiry; negative once expired.</summary>
        public static int DaysRemaining(DateTime expiresAt, DateTime now) =>
            (int)(expiresAt.ToUniversalTime().Date - now.ToUniversalTime().Date).TotalDays;
    }
}
