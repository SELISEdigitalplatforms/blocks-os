using System.ComponentModel;
using System.Diagnostics;
using Blocks.FunctionRunner.Health;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Blocks.FunctionRunner.Cli.Commands
{
    /// <summary>
    /// Removes the containers containerd still holds for Docker after Docker has forgotten them —
    /// the second half of what <see cref="ShimReaper"/> starts. Ending a shim frees its memory; this
    /// deletes the task, the container record and its snapshot, which nothing else ever does.
    /// <para>
    /// Root only (the containerd socket is root's), so it runs inside <c>fnctl police --fix</c>.
    /// Talks to containerd through <c>ctr</c>, every call under a time limit.
    /// </para>
    /// <para>
    /// Safety, in the order it is checked for each container:
    /// <list type="number">
    /// <item>It is in Docker's <c>moby</c> namespace, has a Docker-shaped id, and Docker (asked with
    /// <c>All=true</c>, after containerd was listed) does not list it — <see cref="ContainerdOrphans"/>.</item>
    /// <item>containerd created it at least <see cref="HealthThresholds.ContainerdOrphanMinAge"/> ago.
    /// An age that cannot be read means it is left alone.</item>
    /// <item>Right before anything is changed, Docker is asked once more for this one id; if Docker
    /// knows it now, it is left alone.</item>
    /// </list>
    /// Anything that fails or times out leaves the container for the next run. A run stops after
    /// <see cref="HealthThresholds.ContainerdCleanupMaxPerRun"/> containers or
    /// <see cref="HealthThresholds.ContainerdCleanupBudget"/>, whichever comes first, so a large
    /// backlog is cleared over several runs rather than in one burst on a busy host.
    /// </para>
    /// </summary>
    internal sealed class ContainerdReaper
    {
        private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(20);

        private readonly IDockerClient _docker;
        private readonly DateTimeOffset _now;
        private readonly Action<string> _report;

        public ContainerdReaper(IDockerClient docker, DateTimeOffset now, Action<string> report)
        {
            _docker = docker;
            _now = now;
            _report = report;
        }

        /// <summary>
        /// Counts the forgotten containers and, with <paramref name="fix"/>, removes some of them. Never
        /// throws: whatever goes wrong here is a WARN, so this step can never fail police or a deploy
        /// (a Docker that cannot be reached is reported by police's other checks).
        /// </summary>
        public async Task<PoliceResult> RunAsync(bool fix)
        {
            try
            {
                return await CheckAsync(fix).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return PoliceRules.ContainerdUnreadable($"{ex.GetType().Name}: {ex.Message}");
            }
        }

        private async Task<PoliceResult> CheckAsync(bool fix)
        {
            var list = await CtrAsync(ListTimeout, "containers", "ls", "-q").ConfigureAwait(false);
            if (!list.Ok) return PoliceRules.ContainerdUnreadable(list.Error);

            // containerd first, then Docker: a container created in between is in Docker's list and
            // so is never taken for an orphan.
            var containerdIds = ContainerdOrphans.ParseIds(list.Output);
            var known = await _docker.Containers
                .ListContainersAsync(new ContainersListParameters { All = true }).ConfigureAwait(false);
            var orphans = ContainerdOrphans.Orphans(containerdIds, known.Select(c => c.ID).ToHashSet(StringComparer.Ordinal));

            if (!fix || orphans.Count == 0) return PoliceRules.ForgottenContainers(orphans.Count);

            var tasks = await CtrAsync(ListTimeout, "tasks", "ls").ConfigureAwait(false);
            if (!tasks.Ok) return PoliceRules.ContainerdUnreadable(tasks.Error);
            var statuses = ContainerdOrphans.ParseTaskStatuses(tasks.Output);

            var clock = Stopwatch.StartNew();
            var removed = 0;
            var failed = 0;
            var gone = 0;
            var tried = 0;
            foreach (var id in orphans)
            {
                if (tried >= HealthThresholds.ContainerdCleanupMaxPerRun
                    || clock.Elapsed >= HealthThresholds.ContainerdCleanupBudget)
                {
                    break;
                }

                switch (await RemoveOneAsync(id, statuses.GetValueOrDefault(id)).ConfigureAwait(false))
                {
                    case Outcome.Removed: removed++; tried++; break;
                    case Outcome.Failed: failed++; tried++; break;
                    case Outcome.NotOrphan: gone++; break;
                    default: break; // Too young or unreadable: left for a later run.
                }
            }

            var left = orphans.Count - removed - failed - gone;
            return PoliceRules.ForgottenContainersAfterFix(removed, failed, left);
        }

        private async Task<Outcome> RemoveOneAsync(string id, string? taskStatus)
        {
            var short12 = id[..12];

            var info = await CtrAsync(StepTimeout, "containers", "info", id).ConfigureAwait(false);
            if (!info.Ok)
            {
                return IsNotFound(info.Error) ? Outcome.NotOrphan : Outcome.Left;
            }
            if (!ContainerdOrphans.OldEnough(ContainerdOrphans.ParseCreatedAt(info.Output), _now, HealthThresholds.ContainerdOrphanMinAge))
            {
                return Outcome.Left;
            }

            // The last word before anything changes: Docker is asked about this one id again.
            if (!await DockerForgotAsync(id).ConfigureAwait(false)) return Outcome.NotOrphan;

            if (taskStatus is not null)
            {
                if (ContainerdOrphans.NeedsResume(taskStatus))
                {
                    // Under gVisor a paused task does not die from a kill: thaw it first.
                    var resume = await CtrAsync(StepTimeout, "tasks", "resume", id).ConfigureAwait(false);
                    if (!resume.Ok && !IsNotFound(resume.Error))
                    {
                        _report($"could not resume task {short12}: {resume.Error}");
                        return Outcome.Failed;
                    }
                }

                var task = await CtrAsync(StepTimeout, "tasks", "delete", "--force", id).ConfigureAwait(false);
                if (!task.Ok && !IsNotFound(task.Error))
                {
                    _report($"could not delete task {short12}: {task.Error}");
                    return Outcome.Failed;
                }
            }

            // Deletes the container record and, by default, its snapshot.
            var container = await CtrAsync(StepTimeout, "containers", "delete", id).ConfigureAwait(false);
            if (!container.Ok)
            {
                if (IsNotFound(container.Error)) return Outcome.NotOrphan;
                _report($"could not remove containerd container {short12}: {container.Error}");
                return Outcome.Failed;
            }

            _report($"removed containerd container {short12} (Docker had forgotten it)");
            return Outcome.Removed;
        }

        /// <summary>True only when Docker answers that it has no such container. Any other answer leaves it alone.</summary>
        private async Task<bool> DockerForgotAsync(string id)
        {
            try
            {
                await _docker.Containers.InspectContainerAsync(id).ConfigureAwait(false);
                return false;
            }
            catch (DockerContainerNotFoundException)
            {
                return true;
            }
            catch (Exception ex) when (ex is DockerApiException or HttpRequestException or IOException or TimeoutException or TaskCanceledException)
            {
                return false;
            }
        }

        private static bool IsNotFound(string error) =>
            error.Contains("not found", StringComparison.OrdinalIgnoreCase);

        /// <summary>Runs <c>ctr -n moby …</c>; never throws.</summary>
        private static async Task<CtrResult> CtrAsync(TimeSpan timeout, params string[] args)
        {
            var start = new ProcessStartInfo("ctr")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("-n");
            start.ArgumentList.Add(ContainerdOrphans.DockerNamespace);
            foreach (var arg in args) start.ArgumentList.Add(arg);

            Process? process;
            try
            {
                process = Process.Start(start);
            }
            catch (Win32Exception ex)
            {
                return new CtrResult(false, string.Empty, $"ctr could not be started ({ex.Message})");
            }
            if (process is null) return new CtrResult(false, string.Empty, "ctr could not be started");

            using (process)
            {
                // Both streams are read while waiting, so a full pipe cannot stall the process.
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(timeout);
                try
                {
                    await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                        // Exited just now.
                    }
                    return new CtrResult(false, string.Empty, $"ctr {string.Join(' ', args.Take(2))} timed out after {timeout.TotalSeconds:0} s");
                }

                var output = await stdout.ConfigureAwait(false);
                var error = (await stderr.ConfigureAwait(false)).Trim();
                var firstLine = error.Split('\n', 2)[0].Trim();
                return process.ExitCode == 0
                    ? new CtrResult(true, output, string.Empty)
                    : new CtrResult(false, output, firstLine.Length > 0 ? firstLine : $"ctr exited with {process.ExitCode}");
            }
        }

        private sealed record CtrResult(bool Ok, string Output, string Error);

        private enum Outcome
        {
            Removed,
            Failed,
            NotOrphan,
            Left,
        }
    }
}
