using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Functions.DomainService.TenantApp.Monitor;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>Whether a package lockfile is stored for the next build, and its SHA-256 (hex); never its content.</summary>
    public sealed record FunctionAppLockfileView(bool Set, string? Sha256);

    /// <summary>
    /// The package-lock.json the next build installs from (<c>npm ci</c> when it fits the workspace packages). The
    /// last deploy stores the build's own lockfile; this sets one before a deploy, e.g. the migration tool carrying an old
    /// function's lockfile so transitive versions stay the same. The builder still checks it (registry sources only)
    /// and scans the installed packages.
    /// </summary>
    public interface IFunctionAppLockfileService
    {
        Task<FunctionAppLockfileView> GetAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Stores the lockfile when the stored one still has <paramref name="expectedSha256"/> (null: none stored); 409 otherwise.</summary>
        Task<FunctionAppLockfileView> SetAsync(string tenantId, string? lockfile, string? expectedSha256, string? actor, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppLockfileService"/>
    public sealed class FunctionAppLockfileService(IFunctionAppLockfileRepository lockfiles, IFunctionAppAuditWriter audit) : IFunctionAppLockfileService
    {
        private const int MinLockfileVersion = 2;
        private const int Sha256HexChars = 64;
        private const string ChangedMessage = "The stored lockfile changed. Read it again (GET settings/lockfile) and retry.";

        public async Task<FunctionAppLockfileView> GetAsync(string tenantId, CancellationToken cancellationToken = default)
            => ViewOf(await lockfiles.GetAsync(tenantId, cancellationToken));

        public async Task<FunctionAppLockfileView> SetAsync(string tenantId, string? lockfile, string? expectedSha256, string? actor, CancellationToken cancellationToken = default)
        {
            var problem = LockfileProblem(lockfile) ?? ExpectedProblem(expectedSha256);
            if (problem is not null) throw FunctionAppException.BadRequest(problem);
            var stored = await lockfiles.GetAsync(tenantId, cancellationToken);
            var current = ViewOf(stored);
            if (!string.Equals(current.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw FunctionAppException.Conflict(ChangedMessage);
            if (string.Equals(stored, lockfile, StringComparison.Ordinal)) return current;
            if (!await lockfiles.ReplaceAsync(tenantId, stored, lockfile!, cancellationToken))
                throw FunctionAppException.Conflict(ChangedMessage);
            var view = ViewOf(lockfile);
            await audit.WriteAsync(tenantId, "lockfile.set", actor, new Dictionary<string, string> { ["sha256"] = view.Sha256! }, cancellationToken);
            return view;
        }

        /// <summary>Why a lockfile text is refused: empty, over the size limit, or not an npm v7+ lockfile object.</summary>
        internal static string? LockfileProblem(string? lockfile)
        {
            if (string.IsNullOrEmpty(lockfile) || lockfile.Length > DeployCallbackService.MaxLockfileChars)
                return $"lockfile is a text of 1 to {DeployCallbackService.MaxLockfileChars} characters.";
            try
            {
                using var document = JsonDocument.Parse(lockfile);
                var root = document.RootElement;
                var versionOk = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("lockfileVersion", out var version) && version.ValueKind == JsonValueKind.Number
                    && version.TryGetInt32(out var number) && number >= MinLockfileVersion;
                var packagesOk = versionOk && root.TryGetProperty("packages", out var packages) && packages.ValueKind == JsonValueKind.Object;
                return packagesOk ? null : "lockfile is an npm v7+ package-lock.json (lockfileVersion 2 or 3, with packages).";
            }
            catch (JsonException)
            {
                return "lockfile is not valid JSON.";
            }
        }

        private static string? ExpectedProblem(string? expectedSha256)
            => expectedSha256 is null || (expectedSha256.Length == Sha256HexChars && expectedSha256.All(Uri.IsHexDigit))
                ? null
                : "expectedSha256 is null or 64 hex characters.";

        private static FunctionAppLockfileView ViewOf(string? lockfile)
            => string.IsNullOrEmpty(lockfile)
                ? new FunctionAppLockfileView(false, null)
                : new FunctionAppLockfileView(true, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lockfile))));
    }
}
