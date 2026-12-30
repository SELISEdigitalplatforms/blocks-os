using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Blocks.TestSupport;
using FluentAssertions;
using Mail.DomainService.Mails;
using Mail.DomainService.Services;

namespace Mail.DomainService.Tests.Recording
{
    /// <summary>
    /// Story #373 Phase 2 H12, C16, C7: the logic area's legacy reads (<c>/api/logic/Mail/GetMailBoxMails</c> and
    /// <c>GetMailBoxMail</c>) group on <c>MailId</c>, falling back to <c>MessageId</c>, match either id in the detail,
    /// and never show the attempt row's status when the mail has SES rows. Real MongoDB (EphemeralMongo).
    /// </summary>
    public sealed class LegacyMailboxReadTests : IDisposable
    {
        private static readonly DateTime T0 = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);

        private readonly MailAttemptMongo _mongo = new();
        private readonly string _tenant = MailAttemptMongo.NewTenantId();
        private readonly MailRepository _repository;

        public LegacyMailboxReadTests()
        {
            TestBlocksContext.Set(_tenant);
            _repository = new MailRepository(_mongo.Provider, new PassThroughBlocksDataAccess());
        }

        public void Dispose()
        {
            TestBlocksContext.Clear();
            _mongo.Dispose();
        }

        private Task SeedAsync(params MailBoxEntity[] rows) =>
            _mongo.Tenant(_tenant).GetCollection<MailBoxEntity>("MailBoxEntitys").InsertManyAsync(rows);

        private static MailBoxEntity Attempt(string mailId, MailStatus status, DateTime date) => new()
        {
            ItemId = mailId,
            MessageId = mailId,
            MailId = mailId,
            Subject = "Hello",
            From = "no-reply@x.com",
            To = "a@x.com, b@y.com",
            Status = status,
            Date = date,
            Purpose = "welcome",
        };

        private static MailBoxEntity Ses(string sesId, string? mailId, MailStatus status, DateTime date) => new()
        {
            ItemId = Guid.NewGuid().ToString(),
            MessageId = sesId,
            MailId = mailId,
            Subject = "Hello",
            From = "no-reply@x.com",
            To = "a@x.com",
            Status = status,
            Date = date,
            MailServerConfigurationId = string.Empty,
        };

        private Task<(List<MailBoxEntityResponse> Mails, long TotalCount)> ListAsync(string? status = null) =>
            _repository.GetMailBoxAggregatedMails(new GetMailBoxMails { PageNumber = 0, PageSize = 10, IsInbound = false, Status = status });

        [Theory]
        [InlineData(MailStatus.Delivered)]
        [InlineData(MailStatus.Bounced)]
        public async Task The_list_groups_on_the_mail_id_and_shows_the_SES_status(MailStatus sesStatus)
        {
            // H12, C16: the attempt row is newer than both SES rows, which carry the accept time.
            var mailId = Guid.NewGuid().ToString();
            await SeedAsync(Attempt(mailId, MailStatus.Sent, T0.AddSeconds(1)), Ses("ses-1", mailId, MailStatus.Sent, T0), Ses("ses-1", mailId, sesStatus, T0));

            var (mails, total) = await ListAsync();

            total.Should().Be(1);
            var mail = mails.Single();
            mail.MessageId.Should().Be(mailId);
            mail.Status.Should().Be(sesStatus);
            mail.Timeline.Should().HaveCount(3);
            (await ListAsync(sesStatus.ToString())).TotalCount.Should().Be(1);
            (await ListAsync("Sent")).TotalCount.Should().Be(0);
        }

        [Fact]
        public async Task Rows_without_a_mail_id_group_by_message_id_as_before()
        {
            // C7, C11: an old SES mail, listed and paged (0-based) as before.
            await SeedAsync(Ses("old-1", null, MailStatus.Sent, T0), Ses("old-1", null, MailStatus.Delivered, T0.AddSeconds(2)), Ses("old-2", null, MailStatus.Sent, T0));

            var (mails, total) = await ListAsync();

            total.Should().Be(2);
            mails.Select(m => (m.MessageId, m.Status)).Should().BeEquivalentTo(new[] { ("old-1", MailStatus.Delivered), ("old-2", MailStatus.Sent) });
        }

        [Fact]
        public async Task The_detail_matches_the_mail_id_or_the_message_id_and_prefers_the_SES_row()
        {
            // H12, C16.
            var mailId = Guid.NewGuid().ToString();
            await SeedAsync(Attempt(mailId, MailStatus.Sent, T0.AddSeconds(1)), Ses("ses-2", mailId, MailStatus.Sent, T0), Ses("ses-2", mailId, MailStatus.Bounced, T0));

            var byMailId = await _repository.GetMailBoxMail(mailId, _tenant);
            var bySesId = await _repository.GetMailBoxMail("ses-2", _tenant);

            byMailId.Status.Should().Be(MailStatus.Bounced);
            byMailId.MailId.Should().Be(mailId);
            bySesId.Status.Should().Be(MailStatus.Bounced);
            bySesId.MessageId.Should().Be("ses-2");
        }

        [Fact]
        public async Task An_attempt_row_alone_is_its_own_detail()
        {
            var mailId = Guid.NewGuid().ToString();
            await SeedAsync(Attempt(mailId, MailStatus.Failed, T0));

            var detail = await _repository.GetMailBoxMail(mailId, _tenant);

            detail.ItemId.Should().Be(mailId);
            detail.Status.Should().Be(MailStatus.Failed);
            (await _repository.GetMailBoxMail("nope", _tenant)).Should().BeNull();
        }
    }
}
