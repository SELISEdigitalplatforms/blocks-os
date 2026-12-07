using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Scheduler.DomainService.Repositories;

namespace Scheduler.DomainService.Tests
{
    /// <summary>
    /// <see cref="ScheduleRepository.WithTimeZone"/>: a list read keeps <c>TimeZone</c> even when the tenant's stored
    /// "Schedule" schema definition predates it and the resolver's projection leaves it out.
    /// </summary>
    public class ScheduleRepositoryProjectionTests
    {
        private static string Render(ProjectionDefinition<Schedule> projection) =>
            projection.Render(new RenderArgs<Schedule>(BsonSerializer.LookupSerializer<Schedule>(), BsonSerializer.SerializerRegistry)).ToJson();

        private static ProjectionDefinition<Schedule> Doc(string json) =>
            new BsonDocumentProjectionDefinition<Schedule>(BsonDocument.Parse(json));

        [Fact]
        public void NoProjection_StaysNone()
        {
            ScheduleRepository.WithTimeZone(null).Should().BeNull();
        }

        [Fact]
        public void InclusionProjection_FromAStaleDefinition_GetsTimeZone()
        {
            var result = ScheduleRepository.WithTimeZone(Doc("{ Name: 1, CronExpression: 1, _id: 1 }"));

            Render(result!).Should().Be(BsonDocument.Parse("{ Name: 1, CronExpression: 1, _id: 1, TimeZone: 1 }").ToJson());
        }

        [Fact]
        public void InclusionProjection_ThatAlreadyHasTimeZone_IsUnchanged()
        {
            var projection = Doc("{ Name: 1, TimeZone: 1 }");

            ScheduleRepository.WithTimeZone(projection).Should().BeSameAs(projection);
        }

        [Theory]
        [InlineData("{ Payload: 0 }")]
        [InlineData("{ Payload: false, _id: 1 }")]
        public void ExclusionProjection_IsUnchanged(string json)
        {
            var projection = Doc(json);

            ScheduleRepository.WithTimeZone(projection).Should().BeSameAs(projection);
        }

        // ---------- WithTransferFields (spec #285 6.3) ----------

        [Fact]
        public void NoProjectionStaysNoneForTheExport()
        {
            ScheduleRepository.WithTransferFields(null).Should().BeNull();
        }

        [Fact]
        public void AnInclusionProjectionGetsEveryMissingTransferField()
        {
            var result = ScheduleRepository.WithTransferFields(Doc("{ Name: 1, CronExpression: 1, _id: 1 }"));

            Render(result!).Should().Be(BsonDocument.Parse(
                "{ Name: 1, CronExpression: 1, _id: 1, Description: 1, OrganizationId: 1, Tags: 1, Language: 1, TimeZone: 1, StartDate: 1, EndDate: 1, Payload: 1, Webhook: 1 }").ToJson());
        }

        [Fact]
        public void AnInclusionProjectionWithEveryTransferFieldIsUnchanged()
        {
            var projection = Doc("{ Name: 1, Description: 1, OrganizationId: 1, Tags: 1, Language: 1, CronExpression: 1, TimeZone: 1, StartDate: 1, EndDate: 1, Payload: 1, Webhook: 1 }");

            ScheduleRepository.WithTransferFields(projection).Should().BeSameAs(projection);
        }

        [Theory]
        [InlineData("{ Payload: 0 }")]
        [InlineData("{ Webhook: false, _id: 1 }")]
        public void AnExclusionProjectionIsUnchangedForTheExport(string json)
        {
            var projection = Doc(json);

            ScheduleRepository.WithTransferFields(projection).Should().BeSameAs(projection);
        }
    }
}
