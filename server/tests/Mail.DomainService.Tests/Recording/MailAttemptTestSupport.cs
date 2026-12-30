using System.Collections.Concurrent;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails.Recording;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Mail.DomainService.Tests.Recording
{
    /// <summary>One throwaway database per tenant on the test MongoDB (EphemeralMongo), dropped on dispose.</summary>
    internal sealed class MailAttemptMongo : IDisposable
    {
        private readonly string _prefix = "mar_" + Guid.NewGuid().ToString("N")[..12];
        private readonly ConcurrentDictionary<string, byte> _databases = new();
        private readonly Mock<IDbContextProvider> _provider = new();

        public MailAttemptMongo()
        {
            Client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns((string tenant) => Tenant(tenant));
        }

        public IMongoClient Client { get; }

        public IDbContextProvider Provider => _provider.Object;

        public static string NewTenantId() => "t" + Guid.NewGuid().ToString("N")[..10];

        public IMongoDatabase Tenant(string tenantId)
        {
            var name = _prefix + "_" + tenantId;
            _databases.TryAdd(name, 0);
            return Client.GetDatabase(name);
        }

        public IMongoCollection<BsonDocument> Raw(string tenantId) => Tenant(tenantId).GetCollection<BsonDocument>("MailBoxEntitys");

        public List<string> IndexNames(string tenantId) =>
            Raw(tenantId).Indexes.List().ToList().Select(i => i["name"].AsString).ToList();

        public void Dispose()
        {
            foreach (var name in _databases.Keys)
            {
                Client.DropDatabase(name);
            }
        }
    }

    /// <summary>A tenant's <c>MailBoxEntitys</c> whose index manager is a mock, for the index ensure's failure paths.</summary>
    internal sealed class FakeMailBoxIndexes
    {
        public FakeMailBoxIndexes()
        {
            var collection = new Mock<IMongoCollection<MailBoxEntity>>();
            collection.SetupGet(c => c.Indexes).Returns(Indexes.Object);
            var database = new Mock<IMongoDatabase>();
            database.Setup(d => d.GetCollection<MailBoxEntity>("MailBoxEntitys", It.IsAny<MongoCollectionSettings>())).Returns(collection.Object);
            Provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(database.Object);
        }

        public Mock<IMongoIndexManager<MailBoxEntity>> Indexes { get; } = new();

        public Mock<IDbContextProvider> Provider { get; } = new();

        public int Calls => Indexes.Invocations.Count(i => i.Method.Name == nameof(IMongoIndexManager<MailBoxEntity>.CreateOneAsync));

        public static MongoCommandException CommandError(int code, string codeName) => new(
            new MongoDB.Driver.Core.Connections.ConnectionId(new MongoDB.Driver.Core.Servers.ServerId(
                new MongoDB.Driver.Core.Clusters.ClusterId(1), new System.Net.DnsEndPoint("localhost", 27017))),
            codeName,
            new BsonDocument("createIndexes", "MailBoxEntitys"),
            new BsonDocument { { "ok", 0 }, { "code", code }, { "codeName", codeName } });
    }

    /// <summary>
    /// Keeps the row <see cref="MailAttemptRecorder"/> would write for each attempt it is given; the insert itself is
    /// covered on a real MongoDB by <see cref="MailAttemptRecorderTests"/>.
    /// </summary>
    internal sealed class CapturingAttemptRecorder : IMailAttemptRecorder
    {
        private readonly List<MailBoxEntity> _rows = [];

        public IReadOnlyList<MailBoxEntity> Rows => _rows;

        public Task RecordAsync(MailToBeSent mail, string? error, string? failureCode)
        {
            _rows.Add(MailAttemptRecorder.Row(mail, error, failureCode, DateTime.UtcNow));
            return Task.CompletedTask;
        }

        public void Clear() => _rows.Clear();
    }
}
