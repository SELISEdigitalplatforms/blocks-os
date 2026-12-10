using System.Globalization;
using System.Net.Security;
using System.Text.Json;
using Blocks.Genesis;
using Identifier.DomainService.PlatformAdmin.Certificates;
using Identifier.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Identifier.DomainService.Shared.Certificates
{
    /// <summary>
    /// The HTTPS certificates of a project's verified custom domains and their API domains, as the
    /// shared proxy serves them. Read-only: nothing here renews or changes a certificate.
    /// </summary>
    public interface ICustomDomainCertificateService
    {
        /// <summary>Every verified custom domain of the caller's project, answered from the cache where possible.</summary>
        Task<DomainCertificatesResponse> GetAsync(CancellationToken cancellationToken);

        /// <summary>One domain checked again without the cache, at most once a minute per project.</summary>
        Task<DomainCertificatesResponse> RecheckAsync(RecheckCertificatesRequest request, CancellationToken cancellationToken);
    }

    public static class CertificateStates
    {
        public const string Valid = "valid";
        public const string Expiring = "expiring";
        public const string Expired = "expired";
        public const string Invalid = "invalid";
        public const string Unknown = "unknown";
    }

    public static class CertificateProblems
    {
        public const string NameMismatch = "name_mismatch";
        public const string Untrusted = "untrusted";
        public const string NotYetValid = "not_yet_valid";
        public const string Timeout = "timeout";
        public const string Refused = "refused";
        public const string Dns = "dns";
        public const string NotPublic = "not_public";
        public const string HandshakeFailed = "handshake_failed";
    }

    public class DomainCertificatesResponse : BaseResponse
    {
        /// <summary>The warning window N in days: a certificate with N days or fewer left is "expiring".</summary>
        public int WarningDays { get; set; }

        /// <summary>One item per checked domain, in the project's order.</summary>
        public List<DomainCertificateItem> Domains { get; set; } = new();
    }

    public class DomainCertificateItem
    {
        /// <summary>The domain exactly as stored, so the console can match it to its row.</summary>
        public string Domain { get; set; } = string.Empty;

        /// <summary>The worse of the two certificates' states.</summary>
        public string State { get; set; } = CertificateStates.Unknown;
        public CertificateStatus DomainCertificate { get; set; } = new();
        public CertificateStatus ApiCertificate { get; set; } = new();
    }

    public class CertificateStatus
    {
        public string Host { get; set; } = string.Empty;
        public string State { get; set; } = CertificateStates.Unknown;
        public string? Problem { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public int? DaysRemaining { get; set; }
        public string? Issuer { get; set; }

        /// <summary>The names the served certificate covers; only for a name mismatch.</summary>
        public List<string>? ServedFor { get; set; }

        /// <summary>When the check behind these facts ran, cached or not.</summary>
        public DateTime CheckedAt { get; set; }
    }

    public class RecheckCertificatesRequest
    {
        /// <summary>The domain as stored ("https://app.example.com") or its bare host.</summary>
        public string? Domain { get; set; }
    }

    public sealed partial class CustomDomainCertificateService : ICustomDomainCertificateService
    {
        public const string WarningDaysSetting = "CustomDomainCertificateWarningDays";
        public const int DefaultWarningDays = 5;
        public const int MaxConcurrentChecks = 8;
        public static readonly TimeSpan PerHostTimeout = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan RequestDeadline = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan RecheckWindow = TimeSpan.FromSeconds(60);
        public const long CheckedTtlSeconds = 3600;
        public const long FailureTtlSeconds = 300;

        private const string HostKeyPrefix = "domain-certificates::host::";
        private const string RecheckKeyPrefix = "domain-certificates::recheck::";

        private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web);

        private readonly ILogger<CustomDomainCertificateService> _logger;
        private readonly ITenants _tenants;
        private readonly IConfiguration _configuration;
        private readonly ICacheClient _cache;
        private readonly ITlsCertificateProbe _probe;
        private readonly TimeProvider _time;
        private readonly int _warningDays;

        public CustomDomainCertificateService(
            ILogger<CustomDomainCertificateService> logger,
            ITenants tenants,
            IConfiguration configuration,
            ICacheClient cache,
            ITlsCertificateProbe? probe = null,
            TimeProvider? time = null)
        {
            _logger = logger;
            _tenants = tenants;
            _configuration = configuration;
            _cache = cache;
            _probe = probe ?? new TlsCertificateProbe();
            _time = time ?? TimeProvider.System;
            // Read once: the service is a singleton, so a changed value applies on the next Api start.
            _warningDays = ReadWarningDays(configuration[WarningDaysSetting]);
        }

        public async Task<DomainCertificatesResponse> GetAsync(CancellationToken cancellationToken)
        {
            try
            {
                var tenant = CurrentTenant();
                if (tenant is null) return ProjectNotFound();

                var domains = CheckableDomains(tenant.Applications);
                var session = new CacheSession(this);
                var hosts = domains.SelectMany(d => new[] { d.Host, d.ApiHost }).Distinct(StringComparer.Ordinal).ToList();
                var results = await CheckHostsAsync(hosts, readCache: true, session, cancellationToken).ConfigureAwait(false);

                return Respond(domains, results);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogUnavailable(_logger, ex.GetType().Name);
                return Unavailable();
            }
        }

        public async Task<DomainCertificatesResponse> RecheckAsync(RecheckCertificatesRequest request, CancellationToken cancellationToken)
        {
            try
            {
                var host = DomainManagementService.NormalizeDomain(request?.Domain);
                if (!DomainManagementService.IsValidHostname(host))
                {
                    return Error("invalid_domain", $"{request?.Domain} is not a valid domain name.");
                }

                var tenant = CurrentTenant();
                if (tenant is null) return ProjectNotFound();

                var application = (tenant.Applications ?? new List<Applications>())
                    .FirstOrDefault(a => DomainManagementService.NormalizeDomain(a.Domain) == host);
                if (application is null)
                {
                    return Error("domain_not_found", $"{host} is not registered on this project.");
                }

                // The same selection as the list, so a domain that is not listed cannot be re-checked.
                var domain = CheckableDomains([application]).FirstOrDefault();
                if (domain is null)
                {
                    return Error("domain_not_checkable", "Certificates are checked only for verified custom domains.");
                }

                var session = new CacheSession(this);
                var fresh = await session.TryClaimRecheckAsync(tenant.TenantId).ConfigureAwait(false);
                var hosts = new[] { domain.Host, domain.ApiHost }.Distinct(StringComparer.Ordinal).ToList();

                // Within a minute of the project's last re-check the cache answers, without an error,
                // and only hosts it does not hold are checked.
                var results = await CheckHostsAsync(hosts, readCache: !fresh, session, cancellationToken).ConfigureAwait(false);

                return Respond([domain], results);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogUnavailable(_logger, ex.GetType().Name);
                return Unavailable();
            }
        }

        /// <summary>
        /// The warning window from configuration: a whole number of at least 1, else 5. A value that
        /// was set but rejected is logged once (this runs once per instance, and the service is a singleton).
        /// </summary>
        private int ReadWarningDays(string? configured)
        {
            if (configured is null) return DefaultWarningDays;

            if (int.TryParse(configured, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days >= 1)
            {
                return days;
            }

            LogRejectedWarningDays(_logger, WarningDaysSetting, DefaultWarningDays);
            return DefaultWarningDays;
        }

        private Tenant? CurrentTenant()
        {
            var tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
            return _tenants.GetTenantByID(tenantId);
        }

        /// <summary>
        /// The verified domains that are not platform subdomains, with their API host derived as the
        /// setup guide derives it. A host that is not a valid hostname is skipped with a warning.
        /// </summary>
        private List<CheckedDomain> CheckableDomains(IEnumerable<Applications>? applications)
        {
            var result = new List<CheckedDomain>();
            foreach (var application in applications ?? [])
            {
                if (!application.IsDomainVerified) continue;

                var host = DomainManagementService.NormalizeDomain(application.Domain);
                var type = application.DomainType == DomainType.Unspecified
                    ? IdentifierHelper.ResolveDomainType(host)
                    : application.DomainType;
                if (type == DomainType.PlatformSubdomain) continue;

                var apiHost = IdentifierHelper.BuildApiHost(
                    _configuration["CnameRecordDomain"] ?? string.Empty,
                    host,
                    IdentifierHelper.ResolveCookieDomain(host, DomainManagementService.NormalizeDomain(application.CookieDomain)));

                if (!DomainManagementService.IsValidHostname(host) || !DomainManagementService.IsValidHostname(apiHost))
                {
                    LogSkippedInvalidHost(_logger, host);
                    continue;
                }

                result.Add(new CheckedDomain(application.Domain, host, apiHost));
            }
            return result;
        }

        /// <summary>
        /// Checks each host once: from the cache when allowed, otherwise through the probe, at most
        /// <see cref="MaxConcurrentChecks"/> at a time, each within <see cref="PerHostTimeout"/>, all within
        /// <see cref="RequestDeadline"/>. A host the deadline cut off is answered "timeout" and not cached.
        /// </summary>
        private async Task<Dictionary<string, TlsProbeResult>> CheckHostsAsync(
            List<string> hosts, bool readCache, CacheSession session, CancellationToken cancellationToken)
        {
            var results = new Dictionary<string, TlsProbeResult>(StringComparer.Ordinal);

            if (readCache)
            {
                var cached = await Task.WhenAll(hosts.Select(session.ReadAsync)).ConfigureAwait(false);
                for (var i = 0; i < hosts.Count; i++)
                {
                    if (cached[i] is not null) results[hosts[i]] = cached[i]!;
                }
            }

            var toCheck = hosts.Where(h => !results.ContainsKey(h)).ToList();
            if (toCheck.Count == 0) return results;

            using var deadline = new CancellationTokenSource(RequestDeadline, _time);
            using var checking = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            using var slots = new SemaphoreSlim(MaxConcurrentChecks);

            var checks = await Task.WhenAll(toCheck.Select(host => CheckOneAsync(host, slots, checking.Token))).ConfigureAwait(false);

            // The client went away: the remaining checks were cancelled and nothing is returned.
            cancellationToken.ThrowIfCancellationRequested();

            var writes = new List<Task>();
            foreach (var (host, result, finished) in checks)
            {
                results[host] = result;
                if (finished) writes.Add(session.WriteAsync(host, result));
            }
            await Task.WhenAll(writes).ConfigureAwait(false);

            return results;
        }

        private async Task<(string Host, TlsProbeResult Result, bool Finished)> CheckOneAsync(
            string host, SemaphoreSlim slots, CancellationToken checking)
        {
            try
            {
                await slots.WaitAsync(checking).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return (host, Stamp(TlsProbeResult.Failure(CertificateProblems.Timeout)), false);
            }

            try
            {
                using var hostTimeout = new CancellationTokenSource(PerHostTimeout, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(checking, hostTimeout.Token);

                TlsProbeResult result;
                try
                {
                    // WaitAsync gives up on a probe that ignores its token, so the limits always hold.
                    result = await _probe.CheckAsync(host, linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    result = TlsProbeResult.Failure(CertificateProblems.Timeout);
                }
                catch (Exception ex)
                {
                    LogProbeFailed(_logger, host, ex.GetType().Name);
                    result = TlsProbeResult.Failure(CertificateProblems.HandshakeFailed);
                }

                // A timeout while the request deadline (or the client leaving) had already stopped the
                // checks is the request's cut-off, not the host's answer, so it is not cached.
                var cutOff = result.Problem == CertificateProblems.Timeout && checking.IsCancellationRequested;
                if (result.Problem is not null) LogHostProblem(_logger, host, result.Problem);

                return (host, Stamp(result), !cutOff);
            }
            finally
            {
                slots.Release();
            }
        }

        private TlsProbeResult Stamp(TlsProbeResult result)
        {
            result.CheckedAt = _time.GetUtcNow().UtcDateTime;
            return result;
        }

        private DomainCertificatesResponse Respond(List<CheckedDomain> domains, Dictionary<string, TlsProbeResult> results)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var items = domains.Select(d =>
            {
                var domainCertificate = Evaluate(d.Host, results[d.Host], now, _warningDays);
                var apiCertificate = Evaluate(d.ApiHost, results[d.ApiHost], now, _warningDays);
                return new DomainCertificateItem
                {
                    Domain = d.Stored,
                    State = WorseState(domainCertificate.State, apiCertificate.State),
                    DomainCertificate = domainCertificate,
                    ApiCertificate = apiCertificate,
                };
            }).ToList();

            return new DomainCertificatesResponse { IsSuccess = true, WarningDays = _warningDays, Domains = items };
        }

        /// <summary>One certificate's state from its facts, worked out at response time (spec §6.4 order).</summary>
        public static CertificateStatus Evaluate(string host, TlsProbeResult facts, DateTime now, int warningDays)
        {
            var status = new CertificateStatus { Host = host, CheckedAt = facts.CheckedAt };

            if (facts.Problem is not null || facts.NotAfter is null || facts.NotBefore is null)
            {
                status.State = CertificateStates.Unknown;
                status.Problem = facts.Problem ?? CertificateProblems.HandshakeFailed;
                return status;
            }

            var notAfter = DateTime.SpecifyKind(facts.NotAfter.Value, DateTimeKind.Utc);
            var notBefore = DateTime.SpecifyKind(facts.NotBefore.Value, DateTimeKind.Utc);
            var daysRemaining = CertificateExpiry.DaysRemaining(notAfter, now);

            status.ExpiresAt = notAfter;
            status.DaysRemaining = daysRemaining;
            status.Issuer = facts.Issuer;

            if (notAfter <= now)
            {
                status.State = CertificateStates.Expired;
            }
            else if (notBefore > now)
            {
                status.State = CertificateStates.Invalid;
                status.Problem = CertificateProblems.NotYetValid;
            }
            else if (facts.PolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            {
                status.State = CertificateStates.Invalid;
                status.Problem = CertificateProblems.NameMismatch;
                status.ServedFor = facts.DnsNames.Take(TlsCertificateProbe.MaxDnsNames).ToList();
            }
            else if (facts.PolicyErrors != SslPolicyErrors.None)
            {
                status.State = CertificateStates.Invalid;
                status.Problem = CertificateProblems.Untrusted;
            }
            else
            {
                status.State = daysRemaining <= warningDays ? CertificateStates.Expiring : CertificateStates.Valid;
            }

            return status;
        }

        /// <summary>The item state: expired = invalid > expiring > unknown > valid; the domain certificate's on a tie.</summary>
        public static string WorseState(string domainState, string apiState) =>
            Rank(apiState) > Rank(domainState) ? apiState : domainState;

        private static int Rank(string state) => state switch
        {
            CertificateStates.Expired or CertificateStates.Invalid => 3,
            CertificateStates.Expiring => 2,
            CertificateStates.Unknown => 1,
            _ => 0,
        };

        private static DomainCertificatesResponse ProjectNotFound() =>
            Error("project_not_found", "The project could not be found.");

        private static DomainCertificatesResponse Unavailable() =>
            Error("certificates_unavailable", "Certificates couldn't be checked. Try again later.");

        private static DomainCertificatesResponse Error(string key, string message) =>
            new() { IsSuccess = false, Errors = new Dictionary<string, string> { { key, message } } };

        private sealed record CheckedDomain(string Stored, string Host, string ApiHost);

        /// <summary>
        /// The cache for one request. The first Redis failure turns it off for the rest of the request
        /// (no reads, writes or rate limit) and logs one warning.
        /// </summary>
        private sealed class CacheSession(CustomDomainCertificateService owner)
        {
            private int _down;

            private bool Down => Volatile.Read(ref _down) == 1;

            public async Task<TlsProbeResult?> ReadAsync(string host)
            {
                if (Down) return null;

                string? json;
                try
                {
                    json = await owner._cache.GetStringValueAsync(HostKeyPrefix + host).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                    return null;
                }

                if (string.IsNullOrWhiteSpace(json)) return null;

                try
                {
                    var cached = JsonSerializer.Deserialize<TlsProbeResult>(json, CacheJson);
                    // An entry without a check time is not one this service wrote: a miss, overwritten below.
                    return cached is { CheckedAt.Ticks: > 0 } ? cached : null;
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            public async Task WriteAsync(string host, TlsProbeResult result)
            {
                if (Down) return;

                var ttl = result.Problem is null ? CheckedTtlSeconds : FailureTtlSeconds;
                try
                {
                    await owner._cache.AddStringValueAsync(HostKeyPrefix + host, JsonSerializer.Serialize(result, CacheJson), ttl).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }

            /// <summary>True when this call may skip the cache: no re-check ran for the project in the last minute, or Redis is down.</summary>
            public async Task<bool> TryClaimRecheckAsync(string tenantId)
            {
                try
                {
                    return await owner._cache.CacheDatabase()
                        .StringSetAsync(RecheckKeyPrefix + tenantId, "1", RecheckWindow, When.NotExists)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                    return true;
                }
            }

            private void Fail(Exception ex)
            {
                if (Interlocked.Exchange(ref _down, 1) == 0)
                {
                    LogCacheUnavailable(owner._logger, ex.GetType().Name);
                }
            }
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Setting} is not a whole number of at least 1; using {Days} days")]
        private static partial void LogRejectedWarningDays(ILogger logger, string setting, int days);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping certificate check for {Host}: it or its API host is not a valid hostname")]
        private static partial void LogSkippedInvalidHost(ILogger logger, string host);

        [LoggerMessage(Level = LogLevel.Information, Message = "Certificate check for {Host}: {Problem}")]
        private static partial void LogHostProblem(ILogger logger, string host, string problem);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Certificate probe for {Host} failed unexpectedly ({ExceptionType})")]
        private static partial void LogProbeFailed(ILogger logger, string host, string exceptionType);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Certificate cache unavailable ({ExceptionType}); checking without it for this request")]
        private static partial void LogCacheUnavailable(ILogger logger, string exceptionType);

        [LoggerMessage(Level = LogLevel.Error, Message = "Domain certificates could not be checked ({ExceptionType})")]
        private static partial void LogUnavailable(ILogger logger, string exceptionType);
    }
}
