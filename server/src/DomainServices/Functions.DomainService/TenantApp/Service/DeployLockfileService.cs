using System.Security.Cryptography;
using System.Text;
using Blocks.Genesis;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>
    /// The built lockfile of one deploy, written by the Function BE into its own collection <c>FunctionDeployLockfiles</c>
    /// of the tenant's database before it sends <c>FunctionDeployFinished</c>. OS only reads it.
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionDeployLockfileEntity
    {
        /// <summary>The deploy id.</summary>
        [BsonId] public string Id { get; set; } = string.Empty;
        [BsonElement("tenantId")] public string TenantId { get; set; } = string.Empty;
        /// <summary>SHA-256 (lower-case hex) of <see cref="Lockfile"/> as UTF-8.</summary>
        [BsonElement("sha256")] public string Sha256 { get; set; } = string.Empty;
        /// <summary>The package-lock.json text, byte for byte as built.</summary>
        [BsonElement("lockfile")] public string Lockfile { get; set; } = string.Empty;
        [BsonElement("at")] public DateTime At { get; set; }
    }

    /// <summary>Read-only access to the Function BE's <c>FunctionDeployLockfiles</c>.</summary>
    public interface IDeployLockfileRepository
    {
        Task<FunctionDeployLockfileEntity?> GetAsync(string tenantId, string deployId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IDeployLockfileRepository"/>
    public sealed class DeployLockfileRepository(IDbContextProvider db) : IDeployLockfileRepository
    {
        public async Task<FunctionDeployLockfileEntity?> GetAsync(string tenantId, string deployId, CancellationToken cancellationToken = default)
            => await db.GetCollection<FunctionDeployLockfileEntity>(tenantId, FunctionAppConstants.DeployLockfilesCollection)
                .Find(l => l.Id == deployId && l.TenantId == tenantId).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Takes a build's lockfile from the Function BE's row, checks its SHA-256 and stores it as the one the next build installs from.</summary>
    public interface IDeployLockfileService
    {
        /// <summary>
        /// Nothing happens when the stored lockfile already has <paramref name="sha256"/>. Otherwise the row is read
        /// (<paramref name="tries"/> times while it is not there yet), must hash to <paramref name="sha256"/>, and is stored.
        /// Throws <see cref="FunctionAppException"/> 404 when the row is still missing, 409 when it does not match and 400 when
        /// it is not a lockfile.
        /// </summary>
        Task StoreAsync(string tenantId, string deployId, string? buildId, string sha256, int tries, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IDeployLockfileService"/>
    public sealed class DeployLockfileService(IFunctionAppLockfileRepository lockfiles, IDeployLockfileRepository built) : IDeployLockfileService
    {
        private static readonly TimeSpan RetryGap = TimeSpan.FromSeconds(1);

        /// <summary>Waits between tries; tests set it to return at once.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

        public static string Sha256Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        public async Task StoreAsync(string tenantId, string deployId, string? buildId, string sha256, int tries, CancellationToken cancellationToken = default)
        {
            var stored = await lockfiles.GetAsync(tenantId, cancellationToken);
            if (stored is not null && string.Equals(Sha256Of(stored), sha256, StringComparison.OrdinalIgnoreCase)) return;

            var row = await ReadAsync(tenantId, deployId, Math.Max(1, tries), cancellationToken)
                ?? throw FunctionAppException.NotFound("The lockfile of the deploy is not there yet.");
            if (!string.Equals(row.Sha256, sha256, StringComparison.OrdinalIgnoreCase) || !string.Equals(Sha256Of(row.Lockfile), sha256, StringComparison.OrdinalIgnoreCase))
                throw FunctionAppException.Conflict("The lockfile does not match its hash.");
            if (FunctionAppLockfileService.LockfileProblem(row.Lockfile) is { } problem) throw FunctionAppException.BadRequest(problem);
            await lockfiles.SetAsync(tenantId, row.Lockfile, buildId, cancellationToken);
        }

        /// <summary>The Function BE writes the row before the message; a short wait covers a slow replica.</summary>
        private async Task<FunctionDeployLockfileEntity?> ReadAsync(string tenantId, string deployId, int tries, CancellationToken cancellationToken)
        {
            for (var attempt = 1; ; attempt++)
            {
                var row = await built.GetAsync(tenantId, deployId, cancellationToken);
                if (row is not null || attempt >= tries) return row;
                await Pause(RetryGap * attempt, cancellationToken);
            }
        }
    }
}
