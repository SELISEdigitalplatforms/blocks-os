using FluentAssertions;
using Functions.DomainService.TenantApp.Tenants;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// <c>FunctionAppTenants.Plan.Size</c>, <c>Plan.GraceSeconds</c> and <c>Plan.Scale</c> are set by hand in the database
    /// (blocks-functions README "Tenant pods"): a plan save in OS must never wipe them.
    /// </summary>
    public sealed class FunctionAppPlanStorageTests
    {
        private static BsonDocument SetFields(FunctionAppPlan plan)
        {
            var args = new RenderArgs<FunctionAppTenantEntity>(BsonSerializer.LookupSerializer<FunctionAppTenantEntity>(), BsonSerializer.SerializerRegistry);
            return FunctionAppTenantRepository.PlanUpdate(plan, "u1").Render(args).AsBsonDocument["$set"].AsBsonDocument;
        }

        [Fact]
        public void APlanSave_SetsOnlyThePlanFieldsOsOwns_NeverTheHandSetOnes()
        {
            var set = SetFields(new FunctionAppPlan { Plan = "subscribed", MaxPods = 3 });

            set.Names.Should().BeEquivalentTo("Plan.Plan", "Plan.MaxPods", "UpdatedBy");
            set["Plan.Plan"].AsString.Should().Be("subscribed");
        }

        [Fact]
        public void APlanSaveWithASize_SetsTheSize_AndStillKeepsGraceAndScale()
        {
            var size = new FunctionAppPlanSize { CpuRequest = "120m", CpuLimit = "250m", MemoryRequest = "256Mi", MemoryLimit = "384Mi" };

            var set = SetFields(new FunctionAppPlan { Plan = "free", MaxPods = 1, Size = size });

            set.Names.Should().BeEquivalentTo("Plan.Plan", "Plan.MaxPods", "Plan.Size", "UpdatedBy");
            set["Plan.Size"]["MemoryLimit"].AsString.Should().Be("384Mi");
        }

        [Fact]
        public void ARecordWithHandSetFields_KeepsThemExactlyOnReadAndWrite()
        {
            var scale = new BsonDocument { { "MinPods", 2 }, { "MaxPods", 6 }, { "CpuPercent", 60.0 }, { "CalmSeconds", 900 } };
            var stored = new BsonDocument
            {
                { "_id", "TENANTA" },
                { "Version", 4L },
                { "Plan", new BsonDocument { { "Plan", "subscribed" }, { "MaxPods", 3 }, { "GraceSeconds", 300 }, { "Scale", scale } } },
            };

            var plan = BsonSerializer.Deserialize<FunctionAppTenantEntity>(stored).Plan!;
            var written = new FunctionAppTenantEntity { TenantId = "TENANTA", Plan = plan }.ToBsonDocument()["Plan"].AsBsonDocument;

            written["GraceSeconds"].Should().Be(new BsonInt32(300));
            written["Scale"].Should().Be(scale);
        }

        [Fact]
        public void AHandSetValueOfTheWrongType_NeverBreaksReadingTheRecord()
        {
            var stored = new BsonDocument
            {
                { "_id", "TENANTA" },
                { "Plan", new BsonDocument { { "Plan", "free" }, { "GraceSeconds", "ninety" }, { "Scale", "big" } } },
            };

            var record = BsonSerializer.Deserialize<FunctionAppTenantEntity>(stored);

            record.Plan!.Plan.Should().Be("free");
            record.Plan.GraceSeconds.Should().Be(new BsonString("ninety"));
        }
    }
}
