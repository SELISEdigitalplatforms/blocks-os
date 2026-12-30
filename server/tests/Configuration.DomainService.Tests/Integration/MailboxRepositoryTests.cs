using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using Configuration.DomainService.Mail.Mailbox;
using Configuration.DomainService.Mail.Mailbox.Services;
using FluentAssertions;
using Blocks.Genesis.Entities.Logic;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;

namespace Configuration.DomainService.Tests.Integration
{
    [Collection(MongoIntegrationCollection.Name)]
    public class MailboxRepositoryTests
    {
        private const string CollectionName = "MailBoxEntitys";
        private readonly MongoIntegrationFixture _fixture;

        public MailboxRepositoryTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        private MailboxRepository NewRepository() => new(_fixture.DbContextProvider);

        private Task SeedAsync(params MailBoxEntity[] entities)
            => _fixture.Collection<MailBoxEntity>(CollectionName).InsertManyAsync(entities);

        private static MailBoxEntity Mail(string messageId, string subject, MailStatus status, DateTime date,
            string body = "body", bool inbound = false, string from = "a@x.com", string to = "b@x.com")
            => new()
            {
                ItemId = Guid.NewGuid().ToString("N"),
                MessageId = messageId,
                Subject = subject,
                From = from,
                To = to,
                Body = body,
                Status = status,
                Error = string.Empty,
                Date = date,
                RawMime = string.Empty,
                IsInbound = inbound
            };

        [Fact]
        public async Task GetMailBoxAggregatedMailsAsync_GroupsByMessageAndBuildsTimeline()
        {
            var token = "TKN" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            await SeedAsync(
                Mail("m1-" + token, "Hello " + token, MailStatus.Sent, now.AddMinutes(-2)),
                Mail("m1-" + token, "Hello " + token, MailStatus.Delivered, now.AddMinutes(-1)),
                Mail("m2-" + token, "Other " + token, MailStatus.Sent, now.AddMinutes(-3)));

            var (mails, total) = await NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = token,
                PageNumber = 1,
                PageSize = 10
            });

            total.Should().Be(2);
            var m1 = mails.Single(m => m.MessageId == "m1-" + token);
            m1.Status.Should().Be(MailStatus.Delivered);
            m1.Timeline.Should().HaveCount(2);
        }

        [Fact]
        public async Task GetMailBoxAggregatedMailsAsync_FiltersByLatestStatus()
        {
            var token = "TKN" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            await SeedAsync(
                Mail("d1-" + token, "S " + token, MailStatus.Sent, now.AddMinutes(-2)),
                Mail("d1-" + token, "S " + token, MailStatus.Delivered, now.AddMinutes(-1)),
                Mail("d2-" + token, "S " + token, MailStatus.Sent, now.AddMinutes(-1)));

            var (mails, total) = await NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = token,
                Status = "Delivered",
                PageNumber = 1,
                PageSize = 10
            });

            total.Should().Be(1);
            mails.Single().MessageId.Should().Be("d1-" + token);
        }

        [Fact]
        public async Task GetMailBoxAggregatedMailsAsync_FiltersByInboundAndDateRange()
        {
            var token = "TKN" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            await SeedAsync(
                Mail("in-" + token, "In " + token, MailStatus.Received, now.AddMinutes(-1), inbound: true),
                Mail("out-" + token, "Out " + token, MailStatus.Sent, now.AddMinutes(-1), inbound: false),
                Mail("old-" + token, "Old " + token, MailStatus.Received, now.AddYears(-1), inbound: true));

            var (_, total) = await NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = token,
                IsInbound = true,
                SendDateRange = new DateRange
                {
                    StartDate = now.AddDays(-1).ToString("o"),
                    EndDate = now.ToString("o")
                },
                PageNumber = 1,
                PageSize = 10
            });

            total.Should().Be(1);
        }

        [Fact]
        public async Task GetMailBoxAggregatedMailsAsync_ReturnsEachRowsConfiguration_AndFiltersByIt()
        {
            var token = "TKN" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            var first = Mail("c1-" + token, "In " + token, MailStatus.Received, now.AddMinutes(-2), inbound: true);
            first.MailServerConfigurationId = "cfg-1";
            var second = Mail("c2-" + token, "In " + token, MailStatus.Received, now.AddMinutes(-1), inbound: true);
            second.MailServerConfigurationId = "cfg-2";
            await SeedAsync(first, second);

            var (all, _) = await NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = token,
                IsInbound = true,
                PageNumber = 1,
                PageSize = 10
            });

            all.Select(m => (m.MessageId, m.MailServerConfigurationId)).Should().BeEquivalentTo(new[]
            {
                ("c1-" + token, "cfg-1"),
                ("c2-" + token, "cfg-2")
            });

            var (filtered, total) = await NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = token,
                IsInbound = true,
                MailServerConfigurationId = "cfg-2",
                PageNumber = 1,
                PageSize = 10
            });

            total.Should().Be(1);
            filtered.Single().MessageId.Should().Be("c2-" + token);
        }

        [Theory]
        [InlineData("[")]
        [InlineData("(q3)")]
        [InlineData(".*")]
        public async Task GetMailBoxAggregatedMailsAsync_MatchesTheTypedTextLiterally(string typed)
        {
            var token = "TKN" + Guid.NewGuid().ToString("N");
            await SeedAsync(
                Mail("hit-" + token, $"{token} [a] .* (Q3)", MailStatus.Sent, DateTime.UtcNow),
                Mail("miss-" + token, $"{token} plain q3", MailStatus.Sent, DateTime.UtcNow));
            var search = typed switch { "[" => $"{token} [", "(q3)" => ".* (q3)", _ => $"{token} [a] .*" };

            var (mails, _) = await NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = search,
                PageNumber = 1,
                PageSize = 100
            });

            mails.Select(m => m.MessageId).Should().Contain("hit-" + token).And.NotContain("miss-" + token);
        }

        /// <summary>25 outgoing mails, one row each, the newest first in the list (mail 00 is the newest).</summary>
        private async Task<string> SeedTwentyFiveAsync()
        {
            var token = "PG" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            await SeedAsync(Enumerable.Range(0, 25)
                .Select(i => Mail($"p{i:D2}-{token}", "Paged " + token, MailStatus.Sent, now.AddMinutes(-i)))
                .ToArray());
            return token;
        }

        private Task<(List<MailBoxEntityResponse> Mails, long TotalCount)> PageAsync(string token, int? pageNumber, int pageSize = 10)
        {
            var request = new GetMailBoxMailsRequest { SearchText = token, IsInbound = false, PageSize = pageSize };
            if (pageNumber is int number)
            {
                request.PageNumber = number;
            }
            return NewRepository().GetMailBoxAggregatedMailsAsync(request);
        }

        [Theory] // story #373 Phase 3 H3: page n skips (n-1)*PageSize groups
        [InlineData(1, 0, 10)]
        [InlineData(2, 10, 10)]
        [InlineData(3, 20, 5)]
        public async Task GetMailBoxAggregatedMailsAsync_PagesFromOne(int pageNumber, int firstIndex, int count)
        {
            var token = await SeedTwentyFiveAsync();

            var (mails, total) = await PageAsync(token, pageNumber);

            total.Should().Be(25);
            mails.Select(m => m.MessageId![..3]).Should().Equal(Enumerable.Range(firstIndex, count).Select(i => $"p{i:D2}"));
        }

        [Fact] // story #373 Phase 3 H4, example 5: an omitted page is the first page (it used to skip it)
        public async Task GetMailBoxAggregatedMailsAsync_WithoutAPage_ReturnsTheFirstPage()
        {
            var token = await SeedTwentyFiveAsync();

            var (mails, _) = await PageAsync(token, null);

            mails.Select(m => m.MessageId![..3]).Should().Equal(Enumerable.Range(0, 10).Select(i => $"p{i:D2}"));
        }

        [Theory] // story #373 Phase 3 C5, C9: past the last page, even with a skip beyond int.MaxValue, is empty with the real total
        [InlineData(4, 10)]
        [InlineData(int.MaxValue, 10)]
        [InlineData(int.MaxValue, int.MaxValue)]
        public async Task GetMailBoxAggregatedMailsAsync_BeyondTheLastPage_ReturnsAnEmptyPageWithTheTotal(int pageNumber, int pageSize)
        {
            var token = await SeedTwentyFiveAsync();

            var (mails, total) = await PageAsync(token, pageNumber, pageSize);

            mails.Should().BeEmpty();
            total.Should().Be(25);
        }

        [Fact]
        public async Task GetMailBoxMailAsync_ReturnsLatestAndFallsBackToSentBody()
        {
            var messageId = "single-" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            await SeedAsync(
                Mail(messageId, "Subj", MailStatus.Sent, now.AddMinutes(-3), body: "the-real-body"),
                Mail(messageId, "Subj", MailStatus.Delivered, now.AddMinutes(-1), body: ""));

            var result = await NewRepository().GetMailBoxMailAsync(messageId);

            result.Should().NotBeNull();
            result!.Status.Should().Be(MailStatus.Delivered);
            // Latest (Delivered) had an empty body, so it is backfilled from the Sent record.
            result.Body.Should().Be("the-real-body");
        }

        [Fact]
        public async Task GetMessageIdByItemIdAsync_ReturnsTheRowsMessageId()
        {
            var messageId = "item-" + Guid.NewGuid().ToString("N") + "@mail.gmail.com";
            var row = Mail(messageId, "Subj", MailStatus.Received, DateTime.UtcNow, inbound: true);
            await SeedAsync(row);

            var repository = NewRepository();

            (await repository.GetMessageIdByItemIdAsync(row.ItemId)).Should().Be(messageId);
            (await repository.GetMessageIdByItemIdAsync("nope-" + Guid.NewGuid().ToString("N"))).Should().BeNull();
        }

        [Fact]
        public async Task GetMailBoxMailAsync_WhenMissing_ReturnsNull()
        {
            var result = await NewRepository().GetMailBoxMailAsync("nope-" + Guid.NewGuid().ToString("N"));

            result.Should().BeNull();
        }

        private const int PreviewCap = 8_388_608;

        private static MailBoxEntity Inbound(string messageId, DateTime date, string rawMime)
        {
            var row = Mail(messageId, "Subj", MailStatus.Received, date, inbound: true);
            row.RawMime = rawMime;
            return row;
        }

        // A stored MIME of exactly `length` chars.
        private static string RawOfLength(int length)
        {
            const string head = "Subject: big\r\nContent-Type: text/plain\r\n\r\n";
            return head + new string('a', length - head.Length);
        }

        [Fact]
        public async Task GetMailBoxMailAsync_DoesNotReadTheStoredMime()
        {
            // H8/C6: the metadata read leaves RawMime in MongoDB.
            var messageId = "meta-" + Guid.NewGuid().ToString("N");
            await SeedAsync(Inbound(messageId, DateTime.UtcNow, "Subject: hi\r\n\r\nHello"));

            var result = await NewRepository().GetMailBoxMailAsync(messageId);

            result!.MessageId.Should().Be(messageId);
            result.RawMime.Should().BeNull();
        }

        [Fact]
        public async Task GetRawMimeAsync_ReturnsTheStoredMimeAndItsLength()
        {
            var messageId = "raw-" + Guid.NewGuid().ToString("N");
            const string raw = "Subject: hi\r\nContent-Type: text/plain\r\n\r\nGr\u00fc\u00dfe";
            await SeedAsync(Inbound(messageId, DateTime.UtcNow, raw));

            var result = await NewRepository().GetRawMimeAsync(messageId, null);

            // $strLenCP counts code points, so Latin-1 chars above 0x7F count once, like their byte.
            result!.Length.Should().Be(raw.Length);
            result.RawMime.Should().Be(raw);
        }

        [Fact]
        public async Task GetRawMimeAsync_NoRowWithStoredMime_ReturnsNull()
        {
            // Outbound rows store "" (and older rows may hold null); an unknown message has no rows.
            var messageId = "out-" + Guid.NewGuid().ToString("N");
            var withNull = Mail(messageId, "Subj", MailStatus.Delivered, DateTime.UtcNow);
            withNull.RawMime = null!;
            await SeedAsync(Mail(messageId, "Subj", MailStatus.Sent, DateTime.UtcNow.AddMinutes(-1)), withNull);

            var repository = NewRepository();

            (await repository.GetRawMimeAsync(messageId, null)).Should().BeNull();
            (await repository.GetRawMimeAsync(messageId, PreviewCap)).Should().BeNull();
            (await repository.GetRawMimeAsync("nope-" + Guid.NewGuid().ToString("N"), null)).Should().BeNull();
        }

        [Fact]
        public async Task GetRawMimeAsync_AtTheCap_ReturnsTheMime_AndAboveIt_OnlyTheLength()
        {
            // C4/H8/E3/E4.
            var atCap = "cap-" + Guid.NewGuid().ToString("N");
            var aboveCap = "over-" + Guid.NewGuid().ToString("N");
            await SeedAsync(
                Inbound(atCap, DateTime.UtcNow, RawOfLength(PreviewCap)),
                Inbound(aboveCap, DateTime.UtcNow, RawOfLength(PreviewCap + 1)));

            var repository = NewRepository();
            var at = await repository.GetRawMimeAsync(atCap, PreviewCap);
            var above = await repository.GetRawMimeAsync(aboveCap, PreviewCap);
            var uncapped = await repository.GetRawMimeAsync(aboveCap, null);

            at!.Length.Should().Be(PreviewCap);
            at.RawMime.Should().HaveLength(PreviewCap);
            above!.Length.Should().Be(PreviewCap + 1);
            above.RawMime.Should().BeNull();
            uncapped!.RawMime.Should().HaveLength(PreviewCap + 1);
        }

        [Fact]
        public async Task GetRawMimeAsync_DuplicateInboundRows_ReturnsTheNewest()
        {
            var messageId = "dup-" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            await SeedAsync(
                Inbound(messageId, now.AddMinutes(-5), "Subject: old\r\n\r\nold"),
                Inbound(messageId, now, "Subject: new\r\n\r\nnew"),
                // A newer row without MIME does not hide the stored one.
                Mail(messageId, "Subj", MailStatus.Delivered, now.AddMinutes(1)));

            var result = await NewRepository().GetRawMimeAsync(messageId, null);

            result!.RawMime.Should().Be("Subject: new\r\n\r\nnew");
        }

        [Fact]
        public async Task DetailsReads_ManyRows_ReadTheMimeOnceWithLimitOneAndProjectItOutOfTheFind()
        {
            // C6: command monitoring on a client built from the fixture's connection string.
            var messageId = "mon-" + Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            var rows = Enumerable.Range(0, 50)
                .Select(i => Mail(messageId, "Subj", MailStatus.Delivered, now.AddSeconds(-i)))
                .Append(Inbound(messageId, now.AddMinutes(-1), "Subject: a\r\n\r\na"))
                .Append(Inbound(messageId, now.AddMinutes(-2), "Subject: b\r\n\r\nb"))
                .ToArray();
            await SeedAsync(rows);

            var commands = new ConcurrentQueue<(string Name, BsonDocument Command)>();
            var settings = MongoClientSettings.FromConnectionString(MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(e =>
            {
                if (e.CommandName is "find" or "aggregate"
                    && e.DatabaseNamespace.DatabaseName == _fixture.DatabaseName
                    && e.Command.GetValue(e.CommandName, BsonNull.Value) == CollectionName)
                {
                    commands.Enqueue((e.CommandName, e.Command.DeepClone().AsBsonDocument));
                }
            });
            using var client = new MongoClient(settings);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase()).Returns(client.GetDatabase(_fixture.DatabaseName));
            var repository = new MailboxRepository(provider.Object);

            var mail = await repository.GetMailBoxMailAsync(messageId);
            var raw = await repository.GetRawMimeAsync(messageId, PreviewCap);

            mail!.RawMime.Should().BeNull();
            raw!.RawMime.Should().Be("Subject: a\r\n\r\na");

            var aggregates = commands.Where(c => c.Name == "aggregate").ToList();
            aggregates.Should().ContainSingle();
            aggregates[0].Command["pipeline"].AsBsonArray
                .Should().ContainSingle(stage => stage.AsBsonDocument.Contains("$limit"))
                .Which.AsBsonDocument["$limit"].ToInt32().Should().Be(1);

            var finds = commands.Where(c => c.Name == "find").ToList();
            finds.Should().ContainSingle();
            finds[0].Command["projection"].AsBsonDocument[nameof(MailBoxEntity.RawMime)].ToInt32().Should().Be(0);
        }

        // ---- story #373 Phase 2: attempt rows join their SES rows (group key MailId ?? MessageId) ----

        private static readonly DateTime T0 = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);

        /// <summary>The attempt row of mail <paramref name="mailId"/>: its id, message id and mail id are the mail id.</summary>
        private static MailBoxEntity Attempt(string mailId, MailStatus status, DateTime date, string subject = "Caf\u00e9",
            string? failureCode = null, string? configurationId = "cfg-1") => new()
        {
            ItemId = mailId,
            MessageId = mailId,
            MailId = mailId,
            Subject = subject,
            From = "no-reply@x.com",
            To = "a@x.com, b@y.com",
            Status = status,
            Error = failureCode is null ? null! : $"The mail was not sent ({failureCode}).",
            Date = date,
            IsInbound = false,
            MailServerConfigurationId = configurationId,
            Purpose = "welcome",
            Language = "en-US",
            Provider = "AmazonSes",
            FailureCode = failureCode,
            CorrelationId = "corr-1",
            IsTestMail = false,
        };

        /// <summary>An SES row of mail <paramref name="mailId"/> (null: written before the header existed).</summary>
        private static MailBoxEntity Ses(string sesId, string? mailId, MailStatus status, DateTime date, string subject = "=?utf-8?q?Caf=C3=A9?=")
        {
            var row = Mail(sesId, subject, status, date, body: "", from: "\"Shop\" <no-reply@x.com>", to: "a@x.com");
            row.MailId = mailId;
            row.MailServerConfigurationId = null;
            row.Error = status == MailStatus.Bounced ? "550 5.1.1 unknown" : null!;
            return row;
        }

        private Task<(List<MailBoxEntityResponse> Mails, long TotalCount)> ListAsync(string search, string? status = null, string? configurationId = null)
            => NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = search,
                IsInbound = false,
                Status = status,
                MailServerConfigurationId = configurationId,
                PageNumber = 1,
                PageSize = 10
            });

        [Fact]
        public async Task List_joins_the_attempt_row_and_its_SES_rows_into_one_mail()
        {
            // H8, Example 2: one item keyed by the mail id, the newest SES status, the full timeline (attempt first),
            // and the attempt row's subject, sender, recipients, purpose and provider.
            var mailId = Guid.NewGuid().ToString();
            var sesId = "ses-" + Guid.NewGuid().ToString("N");
            var subject = "Caf\u00e9 " + mailId;
            await SeedAsync(
                Attempt(mailId, MailStatus.Sent, T0.AddSeconds(1), subject),
                Ses(sesId, mailId, MailStatus.Sent, T0),
                Ses(sesId, mailId, MailStatus.Delivered, T0.AddSeconds(3)));

            var (mails, total) = await ListAsync(mailId);
            var mail = mails.Should().ContainSingle().Subject;

            mail.Status.Should().Be(MailStatus.Delivered);
            mail.MailId.Should().Be(mailId);
            mail.Timeline.Select(t => (t.Status, t.Date)).Should().Equal(
                (MailStatus.Sent, T0.AddSeconds(1)), (MailStatus.Sent, T0), (MailStatus.Delivered, T0.AddSeconds(3)));
            mail.MessageId.Should().Be(mailId);
            mail.Subject.Should().Be(subject);
            mail.From.Should().Be("no-reply@x.com");
            mail.To.Should().Be("a@x.com, b@y.com");
            mail.Purpose.Should().Be("welcome");
            mail.Provider.Should().Be("AmazonSes");
            mail.FailureCode.Should().BeNull();
            mail.MailServerConfigurationId.Should().Be("cfg-1");
            total.Should().Be(1);
        }

        [Theory]
        [InlineData(MailStatus.Delivered)]
        [InlineData(MailStatus.Bounced)]
        [InlineData(MailStatus.Complained)]
        [InlineData(MailStatus.Rejected)]
        public async Task An_attempt_row_newer_than_every_SES_row_never_hides_the_SES_status(MailStatus sesStatus)
        {
            // C16, Example 2a: the SES rows carry the accept time; the attempt row's outcome time is newer.
            var mailId = Guid.NewGuid().ToString();
            var sesId = "ses-" + Guid.NewGuid().ToString("N");
            var subject = "Caf\u00e9 " + mailId;
            await SeedAsync(
                Attempt(mailId, MailStatus.Sent, T0.AddSeconds(1), subject),
                Ses(sesId, mailId, MailStatus.Sent, T0),
                Ses(sesId, mailId, sesStatus, T0));

            var (all, _) = await ListAsync(mailId, configurationId: "cfg-1");
            all.Should().ContainSingle().Which.Status.Should().Be(sesStatus);

            (await ListAsync(mailId, status: sesStatus.ToString())).Mails.Should().ContainSingle(m => m.MessageId == mailId);
            (await ListAsync(mailId, status: "Sent")).TotalCount.Should().Be(0);

            // H18: the detail by mail id shows the SES status, date and error with the attempt row's metadata.
            var detail = await NewRepository().GetMailBoxMailAsync(mailId);
            detail!.Status.Should().Be(sesStatus);
            detail.Date.Should().Be(T0);
            detail.Error.Should().Be(sesStatus == MailStatus.Bounced ? "550 5.1.1 unknown" : null);
            detail.MessageId.Should().Be(sesId);
            detail.MailId.Should().Be(mailId);
            detail.Purpose.Should().Be("welcome");
            detail.Language.Should().Be("en-US");
            detail.Provider.Should().Be("AmazonSes");
            detail.CorrelationId.Should().Be("corr-1");
            detail.IsTestMail.Should().BeFalse();
            detail.MailServerConfigurationId.Should().Be("cfg-1");
            detail.Subject.Should().Be(subject);
            detail.From.Should().Be("no-reply@x.com");
            detail.To.Should().Be("a@x.com, b@y.com");
        }

        [Fact]
        public async Task A_failed_attempt_alone_is_listed_and_found_by_the_Failed_filter()
        {
            // H13, H17: a Failed row round-trips as "Failed", with its code.
            var mailId = Guid.NewGuid().ToString();
            await SeedAsync(Attempt(mailId, MailStatus.Failed, T0, subject: "Fail " + mailId, failureCode: "SMTP_CONNECT_FAILED"));

            var (failed, total) = await ListAsync(mailId, status: "Failed");
            var mail = failed.Should().ContainSingle().Subject;
            total.Should().Be(1);
            mail.Status.Should().Be(MailStatus.Failed);
            mail.FailureCode.Should().Be("SMTP_CONNECT_FAILED");
            mail.Error.Should().Be("The mail was not sent (SMTP_CONNECT_FAILED).");
            mail.Timeline.Should().ContainSingle().Which.Status.Should().Be(MailStatus.Failed);
            (await ListAsync(mailId, status: "Sent")).TotalCount.Should().Be(0);

            var raw = await _fixture.Collection<BsonDocument>(CollectionName).Find(new BsonDocument("_id", mailId)).SingleAsync();
            raw["Status"].AsString.Should().Be("Failed");
        }

        [Fact]
        public async Task The_configuration_filter_applies_after_grouping()
        {
            // H9, Example 3: the SES rows have no configuration and stay in their mail's group.
            var mailId = Guid.NewGuid().ToString();
            var sesId = "ses-" + Guid.NewGuid().ToString("N");
            await SeedAsync(
                Attempt(mailId, MailStatus.Sent, T0, subject: "Cfg " + mailId),
                Ses(sesId, mailId, MailStatus.Sent, T0, subject: "Cfg " + mailId),
                Ses(sesId, mailId, MailStatus.Delivered, T0.AddSeconds(2), subject: "Cfg " + mailId));

            var (cfg1, total1) = await ListAsync(mailId, configurationId: "cfg-1");
            total1.Should().Be(1);
            cfg1.Single().Status.Should().Be(MailStatus.Delivered);
            cfg1.Single().Timeline.Should().HaveCount(3);
            (await ListAsync(mailId, configurationId: "cfg-2")).TotalCount.Should().Be(0);
        }

        [Fact]
        public async Task Rows_without_a_mail_id_group_by_message_id_exactly_as_before()
        {
            // C7, Example 6: an old SES group keeps $last for subject, sender and recipients; an inbound row is unchanged.
            var token = "OLD" + Guid.NewGuid().ToString("N");
            var sesId = "ses-" + token;
            var inbound = Mail("in-" + token, "In " + token, MailStatus.Received, T0, inbound: true);
            await SeedAsync(
                Ses(sesId, null, MailStatus.Sent, T0, subject: "First " + token),
                Ses(sesId, null, MailStatus.Delivered, T0.AddSeconds(5), subject: "Last " + token),
                inbound);

            var (outbound, _) = await ListAsync(token);
            var old = outbound.Should().ContainSingle().Subject;
            old.MessageId.Should().Be(sesId);
            old.Status.Should().Be(MailStatus.Delivered);
            old.Subject.Should().Be("Last " + token);
            old.MailId.Should().BeNull();
            old.Purpose.Should().BeNull();

            var (received, _) = await NewRepository().GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = token, IsInbound = true, PageNumber = 1, PageSize = 10
            });
            received.Should().ContainSingle().Which.MessageId.Should().Be("in-" + token);

            var detail = await NewRepository().GetMailBoxMailAsync(sesId);
            detail!.Status.Should().Be(MailStatus.Delivered);
            detail.Subject.Should().Be("Last " + token);
        }

        [Fact]
        public async Task The_detail_opens_by_mail_id_by_SES_id_and_by_any_rows_item_id()
        {
            // H10, H11, A4.
            var mailId = Guid.NewGuid().ToString();
            var sesId = "ses-" + Guid.NewGuid().ToString("N");
            var sesDelivered = Ses(sesId, mailId, MailStatus.Delivered, T0.AddSeconds(3));
            await SeedAsync(Attempt(mailId, MailStatus.Sent, T0.AddSeconds(1)), Ses(sesId, mailId, MailStatus.Sent, T0), sesDelivered);
            var repository = NewRepository();

            (await repository.GetMessageIdByItemIdAsync(mailId)).Should().Be(mailId);
            (await repository.GetMessageIdByItemIdAsync(sesDelivered.ItemId)).Should().Be(mailId);

            var byMailId = await repository.GetMailBoxMailAsync(mailId);
            byMailId!.Status.Should().Be(MailStatus.Delivered);
            byMailId.Purpose.Should().Be("welcome");

            // The SES id alone: its SES rows, without the attempt row's metadata (the CLI's --message-id).
            var bySesId = await repository.GetMailBoxMailAsync(sesId);
            bySesId!.Status.Should().Be(MailStatus.Delivered);
            bySesId.MessageId.Should().Be(sesId);
            bySesId.Purpose.Should().BeNull();
        }

        [Fact]
        public async Task An_attempt_row_alone_is_its_own_detail_without_body_or_mime()
        {
            // C10, Example 1.
            var mailId = Guid.NewGuid().ToString();
            await SeedAsync(Attempt(mailId, MailStatus.Failed, T0, failureCode: "O365_TOKEN_ACQUISITION_FAILED"));

            var detail = await NewRepository().GetMailBoxMailAsync(mailId);

            detail!.ItemId.Should().Be(mailId);
            detail.Status.Should().Be(MailStatus.Failed);
            detail.FailureCode.Should().Be("O365_TOKEN_ACQUISITION_FAILED");
            detail.Body.Should().BeNull();
            (await NewRepository().GetRawMimeAsync(mailId, null)).Should().BeNull();
        }

        [Fact]
        public async Task An_attempt_row_without_a_subject_keeps_the_SES_rows_subject_in_list_and_detail()
        {
            // H18, C7: the detail falls back like the list's $ifNull.
            var mailId = Guid.NewGuid().ToString();
            var attempt = Attempt(mailId, MailStatus.Sent, T0.AddSeconds(1));
            attempt.Subject = null!;
            await SeedAsync(attempt, Ses("ses-nosubj", mailId, MailStatus.Delivered, T0, subject: "Plain subject"));

            var (mails, _) = await ListAsync("Plain subject");
            var detail = await NewRepository().GetMailBoxMailAsync(mailId);

            mails.Should().ContainSingle().Which.Subject.Should().Be("Plain subject");
            detail!.Subject.Should().Be("Plain subject");
            detail.Status.Should().Be(MailStatus.Delivered);
            detail.MailServerConfigurationId.Should().Be("cfg-1");
        }

        [Fact]
        public async Task The_detail_lookup_uses_the_MailId_and_MessageId_indexes()
        {
            // P5: the find with $or on MessageId / MailId is an index scan on both indexes (created as MailAttemptIndex does).
            var collection = _fixture.Collection<MailBoxEntity>(CollectionName);
            await collection.Indexes.CreateManyAsync(
            [
                new CreateIndexModel<MailBoxEntity>(Builders<MailBoxEntity>.IndexKeys.Ascending(m => m.MailId), new CreateIndexOptions { Name = "MailId_1" }),
                new CreateIndexModel<MailBoxEntity>(Builders<MailBoxEntity>.IndexKeys.Ascending(m => m.MessageId), new CreateIndexOptions { Name = "MessageId_1" }),
            ]);
            var mailId = Guid.NewGuid().ToString();
            await SeedAsync(Attempt(mailId, MailStatus.Sent, T0));

            var explain = await _fixture.Database.RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "explain", new BsonDocument
                    {
                        { "find", CollectionName },
                        { "filter", new BsonDocument("$or", new BsonArray { new BsonDocument("MessageId", mailId), new BsonDocument("MailId", mailId) }) },
                    }
                },
                { "verbosity", "queryPlanner" },
            });

            var plan = explain["queryPlanner"]["winningPlan"].ToJson();
            plan.Should().Contain("IXSCAN").And.Contain("MailId_1").And.Contain("MessageId_1").And.NotContain("COLLSCAN");
        }

        [Fact]
        public async Task The_list_is_one_count_and_one_page_aggregation()
        {
            // P3: the precedence and metadata stages run inside the two aggregations, not as extra round trips.
            var commands = new ConcurrentQueue<string>();
            var settings = MongoClientSettings.FromConnectionString(MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace.DatabaseName == _fixture.DatabaseName && e.Command.GetValue(e.CommandName, BsonNull.Value) == CollectionName)
                {
                    commands.Enqueue(e.CommandName);
                }
            });
            using var client = new MongoClient(settings);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase()).Returns(client.GetDatabase(_fixture.DatabaseName));

            await new MailboxRepository(provider.Object).GetMailBoxAggregatedMailsAsync(new GetMailBoxMailsRequest
            {
                SearchText = "p3-" + Guid.NewGuid().ToString("N"), IsInbound = false, PageNumber = 1, PageSize = 10
            });

            commands.Should().Equal("aggregate", "aggregate");
        }
    }
}
