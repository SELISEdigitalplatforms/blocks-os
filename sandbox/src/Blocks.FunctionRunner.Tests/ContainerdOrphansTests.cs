using Blocks.FunctionRunner.Health;
using FluentAssertions;
using Xunit;

namespace Blocks.FunctionRunner.Tests
{
    /// <summary>
    /// Which containerd containers <c>fnctl police --fix</c> may remove. The rule is one-sided: only a
    /// Docker-shaped id that Docker does not list, old enough, is ever a candidate.
    /// </summary>
    public sealed class ContainerdOrphansTests
    {
        private static readonly string IdA = new('a', 64);
        private static readonly string IdB = new('b', 64);
        private static readonly string IdC = new('c', 64);
        private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        [Fact]
        public void Ids_are_read_one_per_line_and_anything_not_a_docker_id_is_skipped()
        {
            // A BuildKit build container in the same namespace has a short random id: never matched.
            var output = $"{IdA}\n  {IdB}  \n\nx8h2kq9w0m3n5p7r1t4v6y8z0\n{IdA.ToUpperInvariant()}\n{IdA}\n";

            ContainerdOrphans.ParseIds(output).Should().Equal(IdA, IdB);
        }

        [Fact]
        public void Nothing_is_read_from_empty_output()
        {
            ContainerdOrphans.ParseIds(string.Empty).Should().BeEmpty();
            ContainerdOrphans.ParseTaskStatuses(string.Empty).Should().BeEmpty();
        }

        [Fact]
        public void Task_statuses_are_read_past_the_header()
        {
            var output = "TASK                                                                PID       STATUS\n"
                + $"{IdA}    4242      RUNNING\n"
                + $"{IdB}    4343      PAUSED\n"
                + "x8h2kq9w0m3n5p7r1t4v6y8z0    11      RUNNING\n"
                + "garbage\n";

            var statuses = ContainerdOrphans.ParseTaskStatuses(output);

            statuses.Should().HaveCount(2);
            statuses[IdA].Should().Be("RUNNING");
            statuses[IdB].Should().Be("PAUSED");
        }

        [Fact]
        public void An_orphan_is_a_docker_id_docker_does_not_list()
        {
            var dockerIds = new HashSet<string>(StringComparer.Ordinal) { IdB };

            ContainerdOrphans.Orphans([IdC, IdA, IdB, "short-id", IdA], dockerIds).Should().Equal(IdA, IdC);
        }

        [Fact]
        public void Every_container_docker_lists_is_left_alone()
        {
            var dockerIds = new HashSet<string>(StringComparer.Ordinal) { IdA, IdB, IdC };

            ContainerdOrphans.Orphans([IdA, IdB, IdC], dockerIds).Should().BeEmpty();
        }

        [Fact]
        public void Created_at_is_read_from_ctr_info()
        {
            var json = "{\"ID\":\"" + IdA + "\",\"Labels\":{},\"CreatedAt\":\"2026-12-04T09:15:30.123456789Z\",\"UpdatedAt\":\"2026-12-04T09:15:30Z\"}";

            // containerd writes nanoseconds; .NET keeps 100 ns ticks, so the last digits round.
            ContainerdOrphans.ParseCreatedAt(json).Should()
                .BeCloseTo(new DateTimeOffset(2026, 12, 4, 9, 15, 30, 123, TimeSpan.Zero), TimeSpan.FromMilliseconds(1));
        }

        [Fact]
        public void Created_at_with_an_offset_is_the_same_instant()
        {
            var json = "{\"CreatedAt\":\"2026-12-04T15:15:30+06:00\"}";

            ContainerdOrphans.ParseCreatedAt(json).Should().Be(new DateTimeOffset(2026, 12, 4, 9, 15, 30, TimeSpan.Zero));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{\"ID\":\"x\"}")]
        [InlineData("{\"CreatedAt\":42}")]
        [InlineData("{\"CreatedAt\":\"yesterday\"}")]
        public void An_unreadable_created_at_is_null(string json)
        {
            ContainerdOrphans.ParseCreatedAt(json).Should().BeNull();
        }

        [Fact]
        public void Only_a_container_at_least_the_minimum_age_is_old_enough_and_an_unknown_age_never_is()
        {
            var min = HealthThresholds.ContainerdOrphanMinAge;

            ContainerdOrphans.OldEnough(Noon - min, Noon, min).Should().BeTrue();
            ContainerdOrphans.OldEnough(Noon - min + TimeSpan.FromSeconds(1), Noon, min).Should().BeFalse();
            ContainerdOrphans.OldEnough(Noon.AddMinutes(5), Noon, min).Should().BeFalse();
            ContainerdOrphans.OldEnough(null, Noon, min).Should().BeFalse();
        }

        [Theory]
        [InlineData("PAUSED", true)]
        [InlineData("PAUSING", true)]
        [InlineData("RUNNING", false)]
        [InlineData("STOPPED", false)]
        [InlineData(null, false)]
        public void A_paused_task_is_resumed_before_it_is_killed(string? status, bool resume)
        {
            ContainerdOrphans.NeedsResume(status).Should().Be(resume);
        }

        [Fact]
        public void Forgotten_containers_never_fail_police_so_a_backlog_cannot_block_a_deploy()
        {
            PoliceRules.ForgottenContainers(0).Level.Should().Be(PoliceLevel.Ok);
            PoliceRules.ForgottenContainers(2653).Level.Should().Be(PoliceLevel.Warn);
            PoliceRules.ForgottenContainersAfterFix(100, 0, 2553).Level.Should().Be(PoliceLevel.Warn);
            PoliceRules.ForgottenContainersAfterFix(98, 2, 0).Level.Should().Be(PoliceLevel.Warn);
            PoliceRules.ForgottenContainersAfterFix(53, 0, 0).Level.Should().Be(PoliceLevel.Ok);
            PoliceRules.ContainerdUnreadable("ctr timed out").Level.Should().Be(PoliceLevel.Warn);

            PoliceRules.ExitCode([
                PoliceRules.ForgottenContainers(2653),
                PoliceRules.ForgottenContainersAfterFix(98, 2, 2553),
                PoliceRules.ContainerdUnreadable("x"),
            ]).Should().Be(0);
        }
    }
}
