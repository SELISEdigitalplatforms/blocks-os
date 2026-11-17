using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Blocks.Genesis.Entities.Os;
using Blocks.Genesis.Notifications;
using Blocks.Secrets;
using BlocksOs.Api.Controllers;
using Cloud.LmtService.Models.ColdRestore;
using Cloud.LmtService.Models.Shared;
using Cloud.LmtService.Repositories.ColdRestore;
using Cloud.LmtService.Repositories.Shared;
using Cloud.LmtService.Services.ArchiveAndDelete;
using Cloud.LmtService.Services.ColdRestore;
using DomainService.Access.Services;
using DomainService.Access;
using DomainService.Certificate;
using DomainService.Dtos;
using DomainService.Entities;
using DomainService.Migration;
using DomainService.Migration.Services;
using DomainService.People;
using DomainService.Projects;
using DomainService.Shared;
using DomainService.Shared.Services;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Os.DataAccess.Notifications;
using XUnitTest.TestHelpers;
using Blocks.TestSupport;
using XUnitTest.TestSupport;
using MigrationCompletionConsumer = global::Worker.Consumers.Migration.MigrationCompletionConsumer;

namespace XUnitTest.Notifications
{
    // The Api-side classes of this file moved to server/tests/Api.Tests/Os/Notifications (Task 6).


    // ── os-data-migration-failed ────────────────────────────────────────────────────────────

    public class MigrationFailedNotificationTests
    {
        private readonly Mock<IMigrationRepository> _repo = new();
        private readonly Mock<IMigrationService> _service = new();
        private readonly RecordingSender _sender = new();

        private MigrationCompletionConsumer Consumer() => new(
            _repo.Object, NullLogger<MigrationCompletionConsumer>.Instance, _service.Object, _sender,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RootTenantId"] = "root-tenant" }).Build());

        private void Given(MigrationTracker tracker, bool updated = true)
        {
            _repo.Setup(r => r.UpdateServiceStatusAsync(It.IsAny<string>(), It.IsAny<MigrationServiceNames>(), It.IsAny<bool>(), It.IsAny<string?>()))
                 .ReturnsAsync(updated);
            _repo.Setup(r => r.GetMigrationTrackerAsync(It.IsAny<string>())).ReturnsAsync(tracker);
            _service.Setup(s => s.AreAllServicesCompleted(It.IsAny<MigrationTracker>()))
                    .Returns<MigrationTracker>(t => new[] { t.IAM, t.Email }.Where(s => s != null).All(s => s!.IsCompleted));
        }

        private static MigrationTracker Tracker(ServiceMigrationStatus iam, ServiceMigrationStatus email, string createdBy = "starter") => new()
        {
            ItemId = "tracker-1",
            ProjectKey = "source",
            TargetedProjectKey = "target",
            TenantGroupId = "grp",
            CreatedBy = createdBy,
            IAM = iam,
            Email = email
        };

        private static MigrationCompletionEvent Event(string service, bool success) =>
            new() { TrackerId = "tracker-1", ServiceName = service, IsSuccess = success };

        [Fact]
        public async Task The_last_report_with_a_failure_tells_the_user_who_started_it_in_the_root_tenant()
        {
            // The failing service reported without a message: the event itself still counts as a failure.
            Given(Tracker(new ServiceMigrationStatus { IsCompleted = true }, new ServiceMigrationStatus { IsCompleted = false }));

            await Consumer().Consume(Event("Email", success: false));

            var sent = _sender.Single(BuiltInNotificationNames.DataMigrationFailed);
            RecordingSender.Recipients(sent).Should().Equal("starter");
            sent.TenantId.Should().Be("root-tenant");
            sent.IsSuccess.Should().BeFalse();
            sent.Description.Should().Be("1 of 2 services failed: Email");
            sent.Ids["trackerId"].Should().Be("tracker-1");
            _service.Verify(s => s.NotifyDataMigrationEvent(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never,
                "the existing success push is unchanged: still only when everything succeeded");
            _service.Verify(s => s.NotifyServiceDataMigrationProgress(false, "source", "target"), Times.Once);
        }

        [Fact]
        public async Task A_success_after_an_earlier_failure_also_ends_the_migration_with_failures()
        {
            Given(Tracker(new ServiceMigrationStatus { IsCompleted = true }, new ServiceMigrationStatus { IsCompleted = false, ErrorMessage = "x" }));
            _service.Setup(s => s.AreAllServicesCompleted(It.IsAny<MigrationTracker>())).Returns(false);

            await Consumer().Consume(Event("IAM", success: true));

            _sender.Single(BuiltInNotificationNames.DataMigrationFailed).Description.Should().EndWith("Email");
        }

        [Fact]
        public async Task Nothing_is_sent_while_another_service_has_not_reported()
        {
            Given(Tracker(new ServiceMigrationStatus { IsCompleted = false }, new ServiceMigrationStatus { IsCompleted = false }));

            await Consumer().Consume(Event("Email", success: false));

            _sender.Sent.Should().BeEmpty();
        }

        [Fact]
        public async Task Nothing_is_sent_when_every_service_succeeded()
        {
            Given(Tracker(new ServiceMigrationStatus { IsCompleted = true }, new ServiceMigrationStatus { IsCompleted = true }));

            await Consumer().Consume(Event("Email", success: true));

            _sender.Sent.Should().BeEmpty();
            _service.Verify(s => s.NotifyDataMigrationEvent(true, "source", "target"), Times.Once);
        }

        [Fact]
        public async Task Nothing_is_sent_when_the_status_update_did_not_apply()
        {
            Given(Tracker(new ServiceMigrationStatus { IsCompleted = true }, new ServiceMigrationStatus { IsCompleted = false }), updated: false);

            await Consumer().Consume(Event("Email", success: false));

            _sender.Sent.Should().BeEmpty();
        }

        [Fact]
        public async Task A_system_started_migration_has_no_recipient()
        {
            Given(Tracker(new ServiceMigrationStatus { IsCompleted = true }, new ServiceMigrationStatus { IsCompleted = false }, createdBy: "system"));

            await Consumer().Consume(Event("Email", success: false));

            RecordingSender.Recipients(_sender.Sent.Single()).Should().BeEmpty();
        }

        [Fact]
        public async Task A_failing_notifier_does_not_fail_the_consumer()
        {
            Given(Tracker(new ServiceMigrationStatus { IsCompleted = true }, new ServiceMigrationStatus { IsCompleted = false }));
            var consumer = new MigrationCompletionConsumer(_repo.Object, NullLogger<MigrationCompletionConsumer>.Instance, _service.Object,
                FailingNotifier.Sender(), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RootTenantId"] = "t" }).Build());

            var act = () => consumer.Consume(Event("Email", success: false));

            await act.Should().NotThrowAsync();
        }
    }
}
