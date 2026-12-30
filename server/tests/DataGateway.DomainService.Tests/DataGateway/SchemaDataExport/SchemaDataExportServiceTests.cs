using System.Runtime.CompilerServices;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;

namespace DataGateway.DomainService.Tests.SchemaDataExport;

/// <summary>
/// #345: the request (§6.1, §6.2, H1, C2–C4, C15), the job's file (§6.5, H2, H3, H7, C9, C11, C12) and the audit row
/// (§6.6, H10), with the stores and the record read faked. The read on a real database is in
/// <see cref="SchemaDataExportMongoTests"/>.
/// </summary>
public sealed class SchemaDataExportServiceTests : IDisposable
{
    private const string Tenant = "tenant-1";
    private const long Version = 7;

    private readonly Mock<IMessageClient> _messages = new();
    private readonly Mock<IGqlDbRepository> _records = new(MockBehavior.Strict);
    private readonly Mock<IDbRepository> _db = new();
    private readonly Mock<ISchemaVersionStore> _versions = new();
    private readonly Mock<IEntityViewStore> _views = new();
    private readonly Mock<ISchemaSnapshotStore> _snapshots = new();
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "sde-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SchemaDataExportService _service;
    private readonly List<ConsumerMessage<SchemaDataExportEvent>> _sent = [];

    public SchemaDataExportServiceTests()
    {
        BlocksTestContext.Set(tenantId: Tenant, userId: "user-1", organizationId: "org-1");
        Directory.CreateDirectory(_temp);
        _versions.Setup(v => v.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Version);
        _views.Setup(v => v.HasVersionAsync(Tenant, Version)).ReturnsAsync(true);
        _views.Setup(v => v.LoadAsync(Tenant, Version, It.IsAny<string>())).ReturnsAsync((SchemaSource?)null);
        _views.Setup(v => v.LoadAsync(Tenant, Version, "Order")).ReturnsAsync(Source());
        _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SchemaDataExportEvent>>()))
            .Callback<ConsumerMessage<SchemaDataExportEvent>>(_sent.Add)
            .Returns(Task.CompletedTask);
        _service = new SchemaDataExportService(_messages.Object, _records.Object, _db.Object, _versions.Object, _views.Object, _snapshots.Object,
            NullLogger<SchemaDataExportService>.Instance)
        {
            TempDirectory = _temp,
            Time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 10, 8, 15, 0, TimeSpan.Zero)),
        };
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        Directory.Delete(_temp, recursive: true);
    }

    /// <summary>The entity's view: Order with a PII phone and a customer DTO with a PII email; a DTO; a system entity.</summary>
    private static SchemaSource Source() => new()
    {
        SchemaDefinitions =
        [
            new SchemaDefinition
            {
                SchemaName = "Order", CollectionName = "Orders", SchemaType = SchemaType.Entity,
                Fields =
                [
                    new FieldDefinition { Name = "total", Type = "Float" },
                    new FieldDefinition { Name = "phone", Type = "String", IsPIIData = true },
                    new FieldDefinition { Name = "customer", Type = "CustomerDto" },
                ],
            },
            new SchemaDefinition
            {
                SchemaName = "CustomerDto", SchemaType = SchemaType.Dto,
                Fields = [new FieldDefinition { Name = "name", Type = "String" }, new FieldDefinition { Name = "email", Type = "String", IsPIIData = true }],
            },
            new SchemaDefinition { SchemaName = "Users", CollectionName = "Users", SchemaType = SchemaType.Entity, IsSystemEntity = true },
        ],
    };

    private static SchemaDataExportEvent Event(string schemaName = "Order") => new()
    {
        FileId = "file-1", ProjectKey = Tenant, SchemaName = schemaName, MessageCoRelationId = "c1",
        CallerUserId = "user-1", CallerTenantId = "root", CallerOrganizationId = "org-1",
    };

    private sealed record ReadCall(string Tenant, string Collection, BsonDocument Filter, BsonDocument Sort, BsonDocument? Projection, int BatchSize);

    private List<ReadCall> SetupRead(params IReadOnlyList<BsonDocument>[] batches) => SetupRead(null, batches);

    private List<ReadCall> SetupRead(Exception? after, params IReadOnlyList<BsonDocument>[] batches)
    {
        var calls = new List<ReadCall>();
        _records.Setup(r => r.ReadBatchesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns((string t, string c, BsonDocument f, BsonDocument s, BsonDocument? p, int b, CancellationToken _) =>
            {
                calls.Add(new ReadCall(t, c, f, s, p, b));
                return Yield(batches, after);
            });
        return calls;
    }

    private static async IAsyncEnumerable<IReadOnlyList<BsonDocument>> Yield(IReadOnlyList<BsonDocument>[] batches, Exception? after,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var batch in batches)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            yield return batch;
        }

        if (after is not null)
            throw after;
    }

    private static BsonDocument Record(string id, double total) => new() { { "_id", id }, { "total", total }, { "customer", new BsonDocument { { "name", "N" }, { "email", "e@x" } } } };

    // ---- request -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Initiate_BlankName_Is_400_SchemaNameRequired_And_Sends_Nothing_C2(string? name)
    {
        var response = await _service.InitiateExportAsync(new ExportSchemaDataRequest { SchemaName = name });

        response.HttpStatusCode.Should().Be(400);
        response.IsSuccess.Should().BeFalse();
        response.Message.Should().Be("SCHEMA_NAME_REQUIRED");
        _sent.Should().BeEmpty();
        _versions.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Ghost")]       // unknown
    [InlineData("Users")]       // a system entity
    [InlineData("CustomerDto")] // a DTO
    [InlineData("order")]       // not the exact stored name
    public async Task Initiate_NotALiveEntity_Is_404_SchemaNotFound_And_Sends_Nothing_C3(string name)
    {
        _views.Setup(v => v.LoadAsync(Tenant, Version, name)).ReturnsAsync(Source());

        var response = await _service.InitiateExportAsync(new ExportSchemaDataRequest { SchemaName = name });

        response.HttpStatusCode.Should().Be(404);
        response.Message.Should().Be("SCHEMA_NOT_FOUND");
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Initiate_NoPublishedVersion_Is_404_C3()
    {
        _versions.Setup(v => v.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(0);

        var response = await _service.InitiateExportAsync(new ExportSchemaDataRequest { SchemaName = "Order" });

        response.HttpStatusCode.Should().Be(404);
        _sent.Should().BeEmpty();
        _views.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Initiate_Live_Entity_Sends_One_Event_For_The_Token_Project_And_Never_Reads_The_Data_H1_C4_C15()
    {
        var response = await _service.InitiateExportAsync(new ExportSchemaDataRequest { SchemaName = "Order", MessageCoRelationId = "c1" });

        response.HttpStatusCode.Should().Be(200);
        response.IsSuccess.Should().BeTrue();
        response.Data!.Acknowledged.Should().BeTrue();
        Guid.TryParse(response.Data.ItemId, out _).Should().BeTrue();
        var message = _sent.Should().ContainSingle().Subject;
        message.ConsumerName.Should().Be("blocks_uds_import_export_listener");
        message.Payload.Should().BeEquivalentTo(new SchemaDataExportEvent
        {
            FileId = response.Data.ItemId!, ProjectKey = Tenant, SchemaName = "Order", MessageCoRelationId = "c1",
            CallerUserId = "user-1", CallerTenantId = Tenant, CallerOrganizationId = "org-1",
        }, o => o.Excluding(e => e.CreatedAt));
        // P1/C15: the strict record repository was never called.
        _records.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Initiate_Version_Without_Views_Reads_The_Snapshot()
    {
        _views.Setup(v => v.HasVersionAsync(Tenant, Version)).ReturnsAsync(false);
        _snapshots.Setup(s => s.LoadAsync(Tenant, Version, It.IsAny<CancellationToken>())).ReturnsAsync(Source());

        var response = await _service.InitiateExportAsync(new ExportSchemaDataRequest { SchemaName = "Order" });

        response.HttpStatusCode.Should().Be(200);
        _snapshots.Verify(s => s.LoadAsync(Tenant, Version, It.IsAny<CancellationToken>()), Times.Once);
        _views.Verify(v => v.LoadAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Initiate_Without_A_Tenant_Throws_Before_Sending()
    {
        BlocksTestContext.Clear();

        var act = () => _service.InitiateExportAsync(new ExportSchemaDataRequest { SchemaName = "Order" });

        await act.Should().ThrowAsync<ArgumentException>();
        _sent.Should().BeEmpty();
    }

    // ---- job: the file -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Build_Writes_Header_Then_Records_With_Exact_Count_And_No_Pii_H2_H3_H7()
    {
        var calls = SetupRead([Record("a1", 1), Record("a2", 2)], [Record("a3", 3)]);

        using (var file = await _service.BuildExportFileAsync(Event()))
        {
            file.FileName.Should().Be("Order_data_20261210081500.json");
            file.RecordCount.Should().Be(3);
            file.PiiFieldsOmitted.Should().Equal("customer.email", "phone");
            file.Length.Should().Be(new FileInfo(file.Path).Length);
            // Only the final file remains while the job uploads, in the job's own directory; the records file is gone (P5).
            Directory.GetFiles(_temp, "*", SearchOption.AllDirectories).Should().Equal(file.Path);
            var jobDirectory = Path.GetDirectoryName(file.Path)!;
            Path.GetDirectoryName(jobDirectory).Should().Be(_temp);
            if (!OperatingSystem.IsWindows())
                System.IO.File.GetUnixFileMode(jobDirectory).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var text = await System.IO.File.ReadAllTextAsync(file.Path);
            text.Should().StartWith("{\"format\":\"blocks.data.schema-data-export\",\"formatVersion\":1,\"schemaName\":\"Order\",\"exportedAt\":\"2026-12-10T08:15:00.000Z\",\"count\":3,\"piiFieldsOmitted\":[\"customer.email\",\"phone\"],\"records\":[");
            using var json = JsonDocument.Parse(text);
            var records = json.RootElement.GetProperty("records").EnumerateArray().ToList();
            records.Should().HaveCount(json.RootElement.GetProperty("count").GetInt32());
            records.Select(r => r.GetProperty("ItemId").GetString()).Should().Equal("a1", "a2", "a3");
            text.Should().NotContain("e@x");
        }

        // P5: disposing the file deletes it and its directory.
        Directory.EnumerateFileSystemEntries(_temp).Should().BeEmpty();

        // P2, C5: one read of the event's project, IsDeleted != true, _id ascending, batches of 1000, PII projected out.
        var call = calls.Should().ContainSingle().Subject;
        call.Tenant.Should().Be(Tenant);
        call.Collection.Should().Be("Orders");
        call.Filter.ToJson().Should().Be(BsonDocument.Parse("{ IsDeleted: { $ne: true } }").ToJson());
        call.Sort.ToJson().Should().Be(BsonDocument.Parse("{ _id: 1 }").ToJson());
        call.BatchSize.Should().Be(1000);
        call.Projection!.Names.Should().Contain(["total", "customer", "CreatedDate"]).And.NotContain("phone");
    }

    [Fact]
    public async Task Build_No_Records_Gives_Count_0_And_An_Empty_Array_H11()
    {
        SetupRead(Array.Empty<BsonDocument>());

        using var file = await _service.BuildExportFileAsync(Event());

        using var json = JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(file.Path));
        json.RootElement.GetProperty("count").GetInt64().Should().Be(0);
        json.RootElement.GetProperty("records").GetArrayLength().Should().Be(0);
        file.RecordCount.Should().Be(0);
    }

    [Fact]
    public async Task Build_Schema_No_Longer_Live_Fails_Without_Reading_C9()
    {
        var act = () => _service.BuildExportFileAsync(Event("Ghost"));

        await act.Should().ThrowAsync<SchemaDataExportException>();
        _records.VerifyNoOtherCalls();
        Directory.EnumerateFileSystemEntries(_temp).Should().BeEmpty();
    }

    [Fact]
    public async Task Build_Read_Failure_Mid_Way_Throws_And_Leaves_No_Temp_File_C10_C11()
    {
        SetupRead(new InvalidOperationException("read failed"), [Record("a1", 1)]);

        var act = () => _service.BuildExportFileAsync(Event());

        await act.Should().ThrowAsync<InvalidOperationException>();
        Directory.EnumerateFileSystemEntries(_temp).Should().BeEmpty();
    }

    [Fact]
    public async Task Build_Without_A_Temp_Directory_Uses_A_Private_Job_Directory_Of_The_System_Temp_Location_Removed_On_Dispose()
    {
        SetupRead([Record("a1", 1)]);
        var service = new SchemaDataExportService(new Mock<IMessageClient>().Object, _records.Object, new Mock<IDbRepository>().Object,
            _versions.Object, _views.Object, _snapshots.Object, NullLogger<SchemaDataExportService>.Instance)
        {
            Time = _service.Time,
        };

        string jobDirectory;
        using (var file = await service.BuildExportFileAsync(Event()))
        {
            jobDirectory = Path.GetDirectoryName(file.Path)!;
            Path.GetFileName(jobDirectory).Should().StartWith("blocks-schema-data-export-");
            Directory.GetFiles(jobDirectory).Should().Equal(file.Path);
            if (!OperatingSystem.IsWindows())
                System.IO.File.GetUnixFileMode(jobDirectory).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.Exists(jobDirectory).Should().BeFalse();
    }

    [Fact]
    public async Task Build_Published_Entity_Without_A_Collection_Fails()
    {
        var source = Source();
        source.SchemaDefinitions[0].CollectionName = "";
        _views.Setup(v => v.LoadAsync(Tenant, Version, "Order")).ReturnsAsync(source);

        var act = () => _service.BuildExportFileAsync(Event());

        await act.Should().ThrowAsync<SchemaDataExportException>();
        _records.VerifyNoOtherCalls();
    }

    // ---- audit ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Audit_Row_Names_The_Caller_Schema_Count_And_Pii_Paths_In_The_Event_Project_H10()
    {
        BsonDocument? written = null;
        string? database = null;
        _db.Setup(d => d.InsertAsync(AuditLogDocument.CollectionName, It.IsAny<BsonDocument>(), It.IsAny<string>()))
            .Callback<string, BsonDocument, string>((_, doc, db) => (written, database) = (doc, db))
            .ReturnsAsync((string _, BsonDocument doc, string _) => doc);
        // The worker's context may be another user: the event's caller is audited.
        BlocksTestContext.Set(tenantId: Tenant, userId: "someone-else");
        var file = new SchemaDataExportFile(Path.Combine(_temp, "f.json"), "Order_data_20261210081500.json", 10, 2, ["customer.email", "phone"]);

        await _service.InsertExportRecordAsync(Event(), file);

        database.Should().Be(Tenant);
        written!["Action"].AsString.Should().Be("schema-data-export");
        written["ResourceType"].AsString.Should().Be("SchemaExport");
        written["ResourceId"].AsString.Should().Be("file-1");
        written["UserId"].AsString.Should().Be("user-1");
        written["TenantId"].AsString.Should().Be(Tenant);
        written["OrganizationId"].AsString.Should().Be("org-1");
        var detail = JsonSerializer.Deserialize<Dictionary<string, string>>(written["Detail"].AsString)!;
        detail.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["FileName"] = "Order_data_20261210081500.json",
            ["SchemaName"] = "Order",
            ["RecordCount"] = "2",
            ["PiiFieldsOmitted"] = "[\"customer.email\",\"phone\"]",
        });
    }
}
