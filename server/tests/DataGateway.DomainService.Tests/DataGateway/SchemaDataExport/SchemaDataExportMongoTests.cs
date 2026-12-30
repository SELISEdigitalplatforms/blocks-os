using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using StackExchange.Redis;

namespace DataGateway.DomainService.Tests.SchemaDataExport;

/// <summary>
/// #345 on the test Mongo: the cursor read (P2, H3), soft delete (H2), the read projection (H4, H5), the project's own
/// database (C5) and the file's exact count, through the real <see cref="GqlDbRepository"/>.
/// </summary>
[Collection("Mongo")]
public sealed class SchemaDataExportMongoTests : IDisposable
{
    private const string Project = "project-a";
    private const string Other = "project-b";

    private readonly IMongoDatabase _projectDb;
    private readonly IMongoDatabase _otherDb;
    private readonly GqlDbRepository _repository;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "sde-mongo-" + Guid.NewGuid().ToString("N"));

    public SchemaDataExportMongoTests(MongoFixture fixture)
    {
        // The request's (worker message's) context names another project: the read must still use the event's.
        BlocksTestContext.Set(tenantId: Other);
        RequestContextAccessor.Clear();
        _projectDb = fixture.CreateDatabase();
        _otherDb = fixture.CreateDatabase();
        Directory.CreateDirectory(_temp);

        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_otherDb);
        provider.Setup(p => p.GetDatabase(Project)).Returns(_projectDb);
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.GetHashValueAsync(It.IsAny<string>())).ReturnsAsync(Array.Empty<HashEntry>());
        var store = new Mock<IDataSourceConfigStore>();
        store.Setup(s => s.LoadAsync(It.IsAny<string>())).ReturnsAsync(new DataSourceRoute(false, "seed-secret", "default", "1"));
        _repository = new GqlDbRepository(provider.Object, cache.Object, new Mock<IDataSourceClientCache>().Object, store.Object);
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        Directory.Delete(_temp, recursive: true);
    }

    private static BsonDocument Doc(int i) => new()
    {
        { "_id", i.ToString("D5") }, { "n", i }, { "phone", "555-" + i }, { "IsDeleted", false },
        { "customer", new BsonDocument { { "name", "c" + i }, { "email", $"u{i}@example.com" } } },
        { "draftOnly", "x" }, { "CreatedDate", new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc) },
    };

    private SchemaDataExportService Service()
    {
        var source = new SchemaSource
        {
            SchemaDefinitions =
            [
                new SchemaDefinition
                {
                    SchemaName = "Order", CollectionName = "Orders", SchemaType = SchemaType.Entity,
                    Fields =
                    [
                        new FieldDefinition { Name = "n", Type = "Int" },
                        new FieldDefinition { Name = "phone", Type = "String", IsPIIData = true },
                        new FieldDefinition { Name = "customer", Type = "CustomerDto" },
                    ],
                },
                new SchemaDefinition
                {
                    SchemaName = "CustomerDto", SchemaType = SchemaType.Dto,
                    Fields = [new FieldDefinition { Name = "name", Type = "String" }, new FieldDefinition { Name = "email", Type = "String", IsPIIData = true }],
                },
            ],
        };
        var versions = new Mock<ISchemaVersionStore>();
        versions.Setup(v => v.GetAsync(Project, It.IsAny<CancellationToken>())).ReturnsAsync(3);
        var views = new Mock<IEntityViewStore>();
        views.Setup(v => v.HasVersionAsync(Project, 3)).ReturnsAsync(true);
        views.Setup(v => v.LoadAsync(Project, 3, "Order")).ReturnsAsync(source);
        return new SchemaDataExportService(new Mock<IMessageClient>().Object, _repository, new Mock<IDbRepository>().Object, versions.Object, views.Object,
            new Mock<ISchemaSnapshotStore>().Object, NullLogger<SchemaDataExportService>.Instance)
        {
            TempDirectory = _temp,
        };
    }

    [Fact]
    public async Task Cursor_Reads_2500_Records_In_3_Batches_Of_At_Most_1000_In_Id_Order_P2_H3()
    {
        // Inserted out of order: the read sorts by _id.
        await _projectDb.GetCollection<BsonDocument>("Orders").InsertManyAsync(Enumerable.Range(0, 2500).Reverse().Select(Doc));

        var sizes = new List<int>();
        var ids = new List<string>();
        await foreach (var batch in _repository.ReadBatchesAsync(Project, "Orders", new BsonDocument(), new BsonDocument("_id", 1), null, 1000))
        {
            sizes.Add(batch.Count);
            ids.AddRange(batch.Select(d => d["_id"].AsString));
        }

        sizes.Should().Equal(1000, 1000, 500);
        ids.Should().HaveCount(2500).And.OnlyHaveUniqueItems().And.BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact]
    public async Task Cursor_On_An_Empty_Collection_Yields_One_Empty_Batch_P2()
    {
        var sizes = new List<int>();
        await foreach (var batch in _repository.ReadBatchesAsync(Project, "Empty", new BsonDocument(), new BsonDocument("_id", 1), null, 1000))
            sizes.Add(batch.Count);

        sizes.Should().Equal(0);
    }

    [Fact]
    public async Task Cursor_Refuses_A_Missing_Tenant_Or_Batch_Size()
    {
        var noTenant = async () => { await foreach (var _ in _repository.ReadBatchesAsync(" ", "Orders", new BsonDocument(), new BsonDocument(), null, 10)) { } };
        var noBatch = async () => { await foreach (var _ in _repository.ReadBatchesAsync(Project, "Orders", new BsonDocument(), new BsonDocument(), null, 0)) { } };

        await noTenant.Should().ThrowAsync<ArgumentException>();
        await noBatch.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Export_File_Has_Every_Live_Record_Once_Without_Pii_Or_Other_Properties_From_The_Event_Project_H2_H4_H5_C5_C6()
    {
        var orders = _projectDb.GetCollection<BsonDocument>("Orders");
        var deleted = Doc(2);
        deleted["IsDeleted"] = true;
        var noFlag = Doc(3);
        noFlag.Remove("IsDeleted");
        await orders.InsertManyAsync([Doc(1), deleted, noFlag, Doc(0)]);
        // Another project's collection of the same name is never read.
        await _otherDb.GetCollection<BsonDocument>("Orders").InsertOneAsync(Doc(9));

        using var file = await Service().BuildExportFileAsync(new()
        {
            FileId = "f1", ProjectKey = Project, SchemaName = "Order",
        });

        var text = await System.IO.File.ReadAllTextAsync(file.Path);
        using var json = JsonDocument.Parse(text);
        var records = json.RootElement.GetProperty("records").EnumerateArray().ToList();
        json.RootElement.GetProperty("count").GetInt64().Should().Be(3).And.Be(file.RecordCount).And.Be(records.Count);
        records.Select(r => r.GetProperty("ItemId").GetString()).Should().Equal("00000", "00001", "00003");
        records.Should().AllSatisfy(r =>
            r.EnumerateObject().Select(p => p.Name).Should().Equal("ItemId", "n", "customer", "CreatedDate"));
        records[0].GetProperty("customer").EnumerateObject().Select(p => p.Name).Should().Equal("name");
        records[0].GetProperty("CreatedDate").GetString().Should().Be("2026-12-01T10:00:00.000Z");
        json.RootElement.GetProperty("piiFieldsOmitted").EnumerateArray().Select(e => e.GetString()).Should().Equal("customer.email", "phone");
        text.Should().NotContain("555-").And.NotContain("@example.com").And.NotContain("draftOnly").And.NotContain("IsDeleted").And.NotContain("00009");
    }
}
