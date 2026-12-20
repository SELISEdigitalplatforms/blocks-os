using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Tenants;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// A <c>FunctionAppTenants</c> record made by a partial upsert must end up with every field (so it can be edited by hand),
    /// and a record that already has values must keep them.
    /// </summary>
    internal static class BsonDocAssert
    {
        public static void BeDoc(this BsonDocument actual, BsonDocument expected) => actual.ToJson().Should().Be(expected.ToJson());
    }

    public sealed class FunctionAppTenantDefaultsTests : IClassFixture<MongoIntegrationFixture>
    {
        private const string Tenant = "T1";
        private readonly MongoIntegrationFixture _mongo;

        public FunctionAppTenantDefaultsTests(MongoIntegrationFixture mongo) => _mongo = mongo;

        private (FunctionAppTenantRepository Repo, IMongoCollection<BsonDocument> Raw) Fresh()
        {
            var raw = _mongo.Database.GetCollection<BsonDocument>(FunctionAppConstants.TenantsCollection);
            raw.DeleteMany(FilterDefinition<BsonDocument>.Empty);
            return (new FunctionAppTenantRepository(_mongo.DbContextProvider), raw);
        }

        private static BsonDocument DefaultPlan => FunctionAppPlan.Default().ToBsonDocument();

        [Fact]
        public async Task TheFirstRecordLive_OnAnEmptyCollection_CreatesTheFullRecord()
        {
            var (repo, raw) = Fresh();

            await repo.RecordLiveAsync(Tenant, "d1", "c1", "u1");

            var doc = raw.Find(new BsonDocument("_id", Tenant)).Single();
            doc["DeployedCommitId"].AsString.Should().Be("c1");
            doc["Plan"].AsBsonDocument.BeDoc(DefaultPlan);
            doc["Config"].AsBsonDocument.Should().BeEmpty();
            doc["SecretNames"].AsBsonArray.Should().BeEmpty();
            doc["PausedFunctions"].AsBsonArray.Should().BeEmpty();
            doc["WebSocketsEnabled"].AsBoolean.Should().BeTrue();
            doc["WorkflowStepEnabled"].AsBoolean.Should().BeTrue();
            doc["Namespace"].AsString.Should().Be(FunctionAppConstants.NamespaceOf(Tenant));
        }

        [Fact]
        public async Task TheFirstSetPlan_StoresThatPlan_AndTheOtherDefaults()
        {
            var (repo, raw) = Fresh();

            await repo.SetPlanAsync(Tenant, new FunctionAppPlan { Plan = "subscribed", MaxPods = 4 }, "u1");

            var doc = raw.Find(new BsonDocument("_id", Tenant)).Single();
            var plan = doc["Plan"].AsBsonDocument;
            plan["Plan"].AsString.Should().Be("subscribed");
            plan["MaxPods"].AsInt32.Should().Be(4);
            plan["Size"].AsBsonDocument.BeDoc(DefaultPlan["Size"].AsBsonDocument);
            doc["Config"].AsBsonDocument.Should().BeEmpty();
            doc["WebSocketsEnabled"].AsBoolean.Should().BeTrue();
        }

        [Fact]
        public async Task ARecordLikeTheDevOne_GetsTheMissingDefaultsOnTheNextWrite_AndKeepsItsValues()
        {
            var (repo, raw) = Fresh();
            raw.InsertOne(new BsonDocument
            {
                { "_id", Tenant }, { "Namespace", "fn-t1" }, { "Version", 3L }, { "DeployedCommitId", "c0" },
                { "Config", new BsonDocument("A", "1") }, { "WebSocketsEnabled", false },
                { "Plan", new BsonDocument { { "Plan", "subscribed" }, { "GraceSeconds", 300 } } },
            });

            await repo.RecordLiveAsync(Tenant, "d1", "c1", "u1");

            var doc = raw.Find(new BsonDocument("_id", Tenant)).Single();
            doc["Config"].AsBsonDocument.BeDoc(new BsonDocument("A", "1"));
            doc["WebSocketsEnabled"].AsBoolean.Should().BeFalse();
            doc["WorkflowStepEnabled"].AsBoolean.Should().BeTrue();
            doc["SecretNames"].AsBsonArray.Should().BeEmpty();
            doc["PausedFunctions"].AsBsonArray.Should().BeEmpty();
            var plan = doc["Plan"].AsBsonDocument;
            plan["Plan"].AsString.Should().Be("subscribed");
            plan["MaxPods"].AsInt32.Should().Be(FunctionAppPlan.DefaultSubscribedMaxPods);
            plan["Size"].AsBsonDocument.BeDoc(DefaultPlan["Size"].AsBsonDocument);
            plan["GraceSeconds"].AsInt32.Should().Be(300);
        }

        [Fact]
        public async Task ASettingsWrite_FillsAMissingPlan_AndNeverChangesAFullOne()
        {
            var (repo, raw) = Fresh();
            var size = new BsonDocument { { "CpuRequest", "1" }, { "CpuLimit", "2" }, { "MemoryRequest", "1Gi" }, { "MemoryLimit", "2Gi" } };
            raw.InsertOne(new BsonDocument { { "_id", Tenant }, { "Namespace", "fn-t1" }, { "Version", 1L }, { "Plan", new BsonDocument { { "Plan", "free" }, { "MaxPods", 1 }, { "Size", size } } } });

            await repo.UpdateSettingsAsync(Tenant, new FunctionAppSettingsChange(SecretNames: ["S"]), "u1");

            var doc = raw.Find(new BsonDocument("_id", Tenant)).Single();
            doc["Plan"].AsBsonDocument["Size"].AsBsonDocument.BeDoc(size);
            doc["SecretNames"].AsBsonArray.Select(v => v.AsString).Should().Equal("S");
            doc["Config"].AsBsonDocument.Should().BeEmpty();
        }
    }
}
