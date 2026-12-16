using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Blocks.FunctionRunner.Health
{
    /// <summary>
    /// Finds containers that containerd still holds for Docker after Docker has forgotten them.
    /// <para>
    /// Killing an orphaned shim (<see cref="ShimScanner"/>) frees its memory, but the container's
    /// record, its task and its snapshot stay in containerd's <c>moby</c> namespace. Nothing lists
    /// them again: the runner, <c>ImageGc</c> and <c>SandboxReaper</c> only see what Docker lists.
    /// One host kept 2,653 of them (with ~21,000 snapshots and a 705 MB containerd database), and
    /// dockerd and containerd spent most of the machine's CPU working through them on every create
    /// and remove.
    /// </para>
    /// <para>
    /// The rule is the shim rule, one-sided on purpose: a container is an orphan only when its id is
    /// a Docker id (64 lowercase hex — BuildKit's own build containers in the same namespace have
    /// shorter ids and are never matched) and Docker, asked with <c>All=true</c>, does not list it.
    /// Docker is the only user of the <c>moby</c> namespace, so a container it does not know can no
    /// longer be started, stopped or used by anything. Anything unreadable is left alone.
    /// </para>
    /// <para>Pure functions of what was read, so the decisions are tested without a host.</para>
    /// </summary>
    public static partial class ContainerdOrphans
    {
        /// <summary>containerd namespace Docker keeps its containers in.</summary>
        public const string DockerNamespace = "moby";

        [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.None, matchTimeoutMilliseconds: 100)]
        private static partial Regex DockerIdPattern();

        /// <summary>Whether <paramref name="id"/> has the shape of a Docker container id.</summary>
        public static bool IsDockerId(string? id) => id is not null && DockerIdPattern().IsMatch(id);

        /// <summary>
        /// The ids in <c>ctr -n moby containers ls -q</c> output (one per line). Lines that are not a
        /// Docker id are skipped.
        /// </summary>
        public static IReadOnlyList<string> ParseIds(string output) =>
            (output ?? string.Empty)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(IsDockerId)
                .Distinct(StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Task status by container id from <c>ctr -n moby tasks ls</c> output: a header line
        /// (<c>TASK PID STATUS</c>), then one line per task. Status is upper case as ctr prints it
        /// (<c>RUNNING</c>, <c>PAUSED</c>, <c>STOPPED</c>, …). Unreadable lines are skipped.
        /// </summary>
        public static IReadOnlyDictionary<string, string> ParseTaskStatuses(string output)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in (output ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 3 || !IsDockerId(fields[0])) continue;
                result[fields[0]] = fields[^1].ToUpperInvariant();
            }
            return result;
        }

        /// <summary>
        /// <c>CreatedAt</c> from <c>ctr -n moby containers info &lt;id&gt;</c> (JSON). Null when it
        /// cannot be read — the caller then leaves the container alone.
        /// </summary>
        public static DateTimeOffset? ParseCreatedAt(string infoJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(infoJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("CreatedAt", out var created)
                    || created.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                return DateTimeOffset.TryParse(created.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
                    ? at
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>The containerd ids Docker does not list, in a stable order.</summary>
        public static IReadOnlyList<string> Orphans(IEnumerable<string> containerdIds, ISet<string> dockerIds) =>
            containerdIds
                .Where(id => IsDockerId(id) && !dockerIds.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Whether an orphan is old enough to remove. A container whose age cannot be read is never old enough.
        /// </summary>
        public static bool OldEnough(DateTimeOffset? createdAt, DateTimeOffset now, TimeSpan minAge) =>
            createdAt is { } at && now - at >= minAge;

        /// <summary>
        /// Whether the task must be resumed before it can be killed: under gVisor a paused task does
        /// not die from a kill (the leak <c>PausedSandbox</c> was written for).
        /// </summary>
        public static bool NeedsResume(string? taskStatus) =>
            taskStatus is "PAUSED" or "PAUSING";
    }
}
