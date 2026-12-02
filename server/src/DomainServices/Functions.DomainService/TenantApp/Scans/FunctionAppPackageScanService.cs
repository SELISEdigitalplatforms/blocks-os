using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Packages;

namespace Functions.DomainService.TenantApp.Scans
{
    /// <summary>
    /// Package check before a package is added or its version changed (warn only). Each verdict is kept 6 hours per
    /// project and <c>name@version</c> (the license rule can differ per project), so only the versions not seen lately
    /// reach the service.
    /// </summary>
    public interface IFunctionAppPackageScanService
    {
        /// <summary>1 to 50 packages with valid npm names and versions (400 otherwise).</summary>
        Task<PackageScanAnswer> ScanAsync(string tenantId, string? userId, IReadOnlyList<PackageRef>? packages, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppPackageScanService"/>
    public sealed partial class FunctionAppPackageScanService : IFunctionAppPackageScanService
    {
        private const int MaxCacheEntries = 5000;
        private readonly IFunctionAppScanClient _client;
        private readonly TimeProvider _clock;
        private readonly ConcurrentDictionary<string, (PackageScanResult Result, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

        public FunctionAppPackageScanService(IFunctionAppScanClient client, TimeProvider? clock = null)
        {
            _client = client;
            _clock = clock ?? TimeProvider.System;
        }

        /// <summary>An exact version or a simple range (<c>1.2.3</c>, <c>^1.2.0</c>, <c>1.0.0-beta.1</c>).</summary>
        [GeneratedRegex("^[\\w.^~<>=+-]{1,64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex VersionPattern();

        public Task<PackageScanAnswer> ScanAsync(string tenantId, string? userId, IReadOnlyList<PackageRef>? packages, CancellationToken cancellationToken = default)
        {
            var wanted = Validate(packages);
            return ScanCoreAsync(tenantId, userId, wanted, cancellationToken);
        }

        private async Task<PackageScanAnswer> ScanCoreAsync(string tenantId, string? userId, IReadOnlyList<PackageRef> wanted, CancellationToken cancellationToken)
        {
            var now = _clock.GetUtcNow();
            var known = new List<PackageScanResult>();
            var missing = new List<PackageRef>();
            foreach (var package in wanted)
            {
                if (_cache.TryGetValue(KeyOf(tenantId, package.Name!, package.Version!), out var hit) && hit.Until > now) known.Add(hit.Result);
                else missing.Add(package);
            }
            if (missing.Count == 0) return new PackageScanAnswer(ScanStatus.Done, known);

            var answer = await _client.ScanPackagesAsync(tenantId, userId, missing, cancellationToken);
            if (answer.Status != ScanStatus.Done) return new PackageScanAnswer(answer.Status, known);

            var fresh = answer.Results.Where(r => !string.IsNullOrEmpty(r.Name) && !string.IsNullOrEmpty(r.Version)).ToList();
            if (_cache.Count + fresh.Count > MaxCacheEntries) _cache.Clear();
            fresh.ForEach(r => _cache[KeyOf(tenantId, r.Name, r.Version)] = (r, now + ScanLimits.PackageCacheLife));
            return new PackageScanAnswer(ScanStatus.Done, [.. known, .. fresh]);
        }

        private static List<PackageRef> Validate(IReadOnlyList<PackageRef>? packages)
        {
            if (packages is null || packages.Count == 0) throw FunctionAppException.BadRequest("Name at least one package.");
            if (packages.Count > ScanLimits.MaxPackages) throw FunctionAppException.BadRequest($"At most {ScanLimits.MaxPackages} packages per check.");
            foreach (var package in packages)
            {
                if (!NpmPackageService.IsValidName(package.Name)) throw FunctionAppException.BadRequest("Not a valid npm package name.");
                if (!IsValidVersion(package.Version)) throw FunctionAppException.BadRequest($"Not a valid version of {package.Name}.");
            }
            return [.. packages.DistinctBy(p => (p.Name, p.Version))];
        }

        private static bool IsValidVersion(string? version)
        {
            if (string.IsNullOrEmpty(version) || version.Length > ScanLimits.MaxVersionLength) return false;
            try
            {
                return VersionPattern().IsMatch(version);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        private static string KeyOf(string tenantId, string name, string version) => $"{tenantId}|{name}@{version}";
    }
}
