using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>Fetches a build's lockfile from the blocks-functions service, checks its SHA-256 and stores it as the one the next build installs from.</summary>
    public interface IDeployLockfileService
    {
        /// <summary>
        /// Nothing happens when the stored lockfile already has <paramref name="sha256"/>. Otherwise the lockfile is fetched
        /// (<paramref name="tries"/> times while the service answers 503), must hash to <paramref name="sha256"/>, and is stored.
        /// Throws when it cannot be fetched, does not match, or is not a lockfile.
        /// </summary>
        Task StoreAsync(string tenantId, string deployId, string? buildId, string sha256, int tries, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IDeployLockfileService"/>
    public sealed class DeployLockfileService(IFunctionAppLockfileRepository lockfiles, IFunctionsServiceClient service) : IDeployLockfileService
    {
        private static readonly TimeSpan RetryGap = TimeSpan.FromSeconds(2);

        /// <summary>Waits between tries; tests set it to return at once.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

        public static string Sha256Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        public async Task StoreAsync(string tenantId, string deployId, string? buildId, string sha256, int tries, CancellationToken cancellationToken = default)
        {
            var stored = await lockfiles.GetAsync(tenantId, cancellationToken);
            if (stored is not null && string.Equals(Sha256Of(stored), sha256, StringComparison.OrdinalIgnoreCase)) return;

            var text = await FetchAsync(deployId, tries, cancellationToken);
            if (!string.Equals(Sha256Of(text), sha256, StringComparison.OrdinalIgnoreCase))
                throw FunctionAppException.Conflict("The lockfile does not match its hash.");
            if (FunctionAppLockfileService.LockfileProblem(text) is { } problem) throw FunctionAppException.BadRequest(problem);
            await lockfiles.SetAsync(tenantId, text, buildId, cancellationToken);
        }

        /// <summary>The service answers 503 while it is down or restarting: tried a few times; any other refusal (a 404) will not heal.</summary>
        private async Task<string> FetchAsync(string deployId, int tries, CancellationToken cancellationToken)
        {
            var path = $"/v1/deploys/{Uri.EscapeDataString(deployId)}/lockfile";
            for (var attempt = 1; attempt < tries; attempt++)
            {
                try
                {
                    return LockfileText(await service.GetTextAsync(path, null, cancellationToken));
                }
                catch (FunctionAppException ex) when (ex.StatusCode == 503)
                {
                    await Pause(RetryGap * attempt, cancellationToken);
                }
            }

            // The last try: its failure goes to the caller.
            return LockfileText(await service.GetTextAsync(path, null, cancellationToken));
        }

        /// <summary>The lockfile as the service holds it: its raw text, or the <c>lockfile</c> text of a small JSON wrapper.</summary>
        internal static string LockfileText(string body)
        {
            if (body.AsSpan().TrimStart().StartsWith("{"))
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;
                    if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("lockfileVersion", out _)
                        && root.TryGetProperty("lockfile", out var wrapped) && wrapped.ValueKind == JsonValueKind.String)
                        return wrapped.GetString() ?? string.Empty;
                }
                catch (JsonException)
                {
                    // Not JSON: hashed as it is, and refused by the hash check.
                }
            }
            return body;
        }
    }
}
