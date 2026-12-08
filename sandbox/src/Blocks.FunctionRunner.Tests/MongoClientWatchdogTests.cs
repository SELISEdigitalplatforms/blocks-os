using System.Net;
using Blocks.FunctionRunner.Sandbox;
using Blocks.FunctionRunner.SecretStore;
using Docker.DotNet;
using FluentAssertions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Blocks.FunctionRunner.Tests
{
    /// <summary>
    /// The runner restarts itself when the Mongo client behind the secret store is in the driver's
    /// terminal "no servers" state (prod, 2026-12-08), or when the store has failed for a long
    /// time with no success.
    /// </summary>
    [Collection(nameof(ExitCodeTests))]
    public sealed class MongoClientWatchdogTests : IDisposable
    {
        /// <summary>Verbatim shape of the prod log line.</summary>
        internal const string DeadClusterMessage =
            "A timeout occurred after 29999ms selecting a server using CompositeServerSelector{ Selectors = "
            + "ReadPreferenceServerSelector{ ReadPreference = { Mode : Primary } }, LatencyLimitingServerSelector{ "
            + "AllowedLatencyRange = 00:00:00.0150000 }, OperationsCountServerSelector }. Client view of cluster "
            + "state is { ClusterId : \"2\", Type : \"Standalone\", State : \"Disconnected\", Servers : [] }.";

        private const string LiveClusterMessage =
            "A timeout occurred after 15000ms selecting a server using CompositeServerSelector{ ... }. Client view "
            + "of cluster state is { ClusterId : \"1\", Type : \"Unknown\", State : \"Disconnected\", Servers : "
            + "[{ ServerId: \"{ ClusterId : 1, EndPoint : \"10.0.0.1:27017\" }\", State: \"Disconnected\" }] }.";

        private readonly CapturingLoggerProvider _logs = new();
        private readonly FakeLifetime _lifetime = new();
        private readonly ManualTime _time = new();
        private readonly int _exitCodeBefore = Environment.ExitCode;

        public void Dispose() => Environment.ExitCode = _exitCodeBefore;

        private MongoClientWatchdog Watchdog() => new(_lifetime, _logs.For<MongoClientWatchdog>(), _time);

        [Fact]
        public void The_prod_message_is_recognised_as_terminal_even_when_wrapped()
        {
            MongoClientWatchdog.IsTerminal(new TimeoutException(DeadClusterMessage)).Should().BeTrue();
            MongoClientWatchdog.IsTerminal(new InvalidOperationException("x", new TimeoutException(DeadClusterMessage)))
                .Should().BeTrue();
            MongoClientWatchdog.IsTerminal(new AggregateException(new TimeoutException(DeadClusterMessage)))
                .Should().BeTrue();
        }

        [Fact]
        public void A_cluster_that_still_has_servers_is_not_terminal()
        {
            MongoClientWatchdog.IsTerminal(new TimeoutException(LiveClusterMessage)).Should().BeFalse();
            MongoClientWatchdog.IsTerminal(new OperationCanceledException()).Should().BeFalse();
            MongoClientWatchdog.IsTerminal(null).Should().BeFalse();
        }

        [Fact]
        public void Three_terminal_failures_within_two_minutes_stop_the_host_once_with_a_nonzero_exit()
        {
            var watchdog = Watchdog();

            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));
            _time.Advance(TimeSpan.FromSeconds(30));
            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));
            _lifetime.StopCalls.Should().Be(0);
            _time.Advance(TimeSpan.FromSeconds(30));
            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));
            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));

            _lifetime.StopCalls.Should().Be(1);
            Environment.ExitCode.Should().Be(MongoClientWatchdog.ExitCode);
            _logs.All.Should().Contain("Restarting the runner");
        }

        [Fact]
        public void Terminal_failures_spread_wider_than_the_window_do_not_stop_the_host()
        {
            var watchdog = Watchdog();

            for (var i = 0; i < 5; i++)
            {
                watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));
                _time.Advance(TimeSpan.FromMinutes(1.5));
            }

            _lifetime.StopCalls.Should().Be(0);
        }

        [Fact]
        public void A_recent_success_holds_off_the_terminal_trigger()
        {
            var watchdog = Watchdog();

            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));
            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));
            watchdog.RecordSuccess();
            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));
            watchdog.RecordFailure(new TimeoutException(DeadClusterMessage));

            _lifetime.StopCalls.Should().Be(0);
        }

        [Fact]
        public void Ten_minutes_of_nothing_but_failures_stops_the_host()
        {
            var watchdog = Watchdog();
            _time.Advance(TimeSpan.FromMinutes(11)); // past the start-up grace

            for (var i = 0; i < 25; i++) // 12 minutes of failures, 30 s apart
            {
                watchdog.RecordFailure(new TimeoutException("some other shape"));
                _time.Advance(TimeSpan.FromSeconds(30));
            }

            _lifetime.StopCalls.Should().Be(1);
        }

        [Fact]
        public void A_long_outage_right_after_start_waits_out_the_grace_period()
        {
            var watchdog = Watchdog();

            for (var i = 0; i < 18; i++) // 9 minutes
            {
                watchdog.RecordFailure(new TimeoutException("some other shape"));
                _time.Advance(TimeSpan.FromSeconds(30));
            }

            _lifetime.StopCalls.Should().Be(0);
        }

        [Fact]
        public void Failures_broken_up_by_successes_never_stop_the_host()
        {
            var watchdog = Watchdog();
            _time.Advance(TimeSpan.FromMinutes(11));

            for (var i = 0; i < 40; i++)
            {
                watchdog.RecordFailure(new TimeoutException("blip"));
                _time.Advance(TimeSpan.FromSeconds(30));
                if (i % 5 == 4) watchdog.RecordSuccess();
            }

            _lifetime.StopCalls.Should().Be(0);
        }

        [Fact]
        public void A_runsc_stopped_refusal_means_the_run_already_ended()
        {
            var stopped = new DockerApiException(HttpStatusCode.InternalServerError,
                "{\"message\":\"Cannot update container 78c9: /var/lib/docker/runtimes/runsc.X did not terminate "
                + "successfully: exit status 128: setting resources: cannot set resources for container \\\"78c9\\\" "
                + "in state stopped\\n\"}");
            var other = new DockerApiException(HttpStatusCode.InternalServerError, "{\"message\":\"cgroup write failed\"}");

            DockerSandbox.ContainerAlreadyStopped(stopped).Should().BeTrue();
            DockerSandbox.ContainerAlreadyStopped(other).Should().BeFalse();
            DockerSandbox.ContainerAlreadyStopped(new IOException("in state stopped")).Should().BeFalse(
                "only the engine's own refusal is trusted; a transport error says nothing about the container");
        }

        internal sealed class FakeLifetime : IHostApplicationLifetime
        {
            public int StopCalls { get; private set; }
            public CancellationToken ApplicationStarted => CancellationToken.None;
            public CancellationToken ApplicationStopping => CancellationToken.None;
            public CancellationToken ApplicationStopped => CancellationToken.None;
            public void StopApplication() => StopCalls++;
        }

        private sealed class ManualTime : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 12, 8, 7, 26, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => _now;
            public void Advance(TimeSpan by) => _now += by;
        }
    }

    /// <summary>Tests that touch <see cref="Environment.ExitCode"/> run one at a time.</summary>
    [CollectionDefinition(nameof(ExitCodeTests), DisableParallelization = true)]
    public sealed class ExitCodeTests
    {
    }
}
