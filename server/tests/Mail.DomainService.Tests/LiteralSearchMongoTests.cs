using Blocks.Genesis.Entities.Logic;
using Blocks.Genesis.Entities.Os;
using Blocks.TestSupport;
using FluentAssertions;
using Mail.DomainService.Mails;
using Mail.DomainService.Services;
using Mail.DomainService.Template.Services;
using Mail.DomainService.Tests.Recording;

namespace Mail.DomainService.Tests
{
    /// <summary>
    /// The logic area's mail searches match the typed text literally: an unbalanced pattern such as <c>[</c> used to
    /// fail the query, and <c>.*</c> matched everything. Real MongoDB (EphemeralMongo).
    /// </summary>
    public sealed class LiteralSearchMongoTests : IDisposable
    {
        private static readonly string[] _texts = ["Welcome Mail", "Sales (Q3) [new]", "v1.2", "v1x2", "a.*b"];

        private readonly MailAttemptMongo _mongo = new();
        private readonly string _tenant = MailAttemptMongo.NewTenantId();

        public LiteralSearchMongoTests() => TestBlocksContext.Set(_tenant);

        public void Dispose()
        {
            TestBlocksContext.Clear();
            _mongo.Dispose();
        }

        public static TheoryData<string, string[]> Searches => new()
        {
            { "[", ["Sales (Q3) [new]"] },
            { "(q3)", ["Sales (Q3) [new]"] },
            { ".*", ["a.*b"] },
            { "v1.2", ["v1.2"] },
            { "welcome mail", ["Welcome Mail"] },
        };

        [Theory]
        [MemberData(nameof(Searches))]
        public async Task The_template_search_is_literal(string search, string[] expected)
        {
            await _mongo.Tenant(_tenant).GetCollection<EmailTemplate>("EmailTemplates")
                .InsertManyAsync(_texts.Select(t => new EmailTemplate { ItemId = Guid.NewGuid().ToString(), Name = t, TemplateSubject = "Subject" }));

            var page = await new TemplateRepository(_mongo.Provider).GetsAsync(new GetAllTemplates { PageSize = 10, SearchKey = search });

            page.Templates.Select(t => t.Name).Should().BeEquivalentTo(expected);
        }

        [Theory]
        [MemberData(nameof(Searches))]
        public async Task Both_mailbox_searches_are_literal(string search, string[] expected)
        {
            await _mongo.Tenant(_tenant).GetCollection<MailBoxEntity>("MailBoxEntitys").InsertManyAsync(_texts.Select(t => new MailBoxEntity
            {
                ItemId = Guid.NewGuid().ToString(),
                MessageId = Guid.NewGuid().ToString(),
                Subject = t,
                From = "no-reply@x.com",
                To = "a@x.com",
                Status = MailStatus.Sent,
                Date = DateTime.UtcNow,
            }));
            var repository = new MailRepository(_mongo.Provider, new PassThroughBlocksDataAccess());
            var request = new GetMailBoxMails { PageNumber = 0, PageSize = 10, SearchText = search };

            (await repository.GetMailBoxAggregatedMails(request)).Mails.Select(m => m.Subject).Should().BeEquivalentTo(expected);
            (await repository.GetMailBoxMails(request)).Mails.Select(m => m.Subject).Should().BeEquivalentTo(expected);
        }
    }
}
