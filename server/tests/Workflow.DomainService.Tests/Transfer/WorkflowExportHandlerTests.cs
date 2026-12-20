using System.Text;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Transfer;

namespace Workflow.DomainService.Tests.Transfer;

/// <summary>The export job (spec #284 6.3, 12.2): the file, what is never written, masking, limits, and the requester's context.</summary>
public sealed class WorkflowExportHandlerTests : IDisposable
{
    private readonly Mock<IWorkflowRepository> _repo = new(MockBehavior.Strict);

    public WorkflowExportHandlerTests() => TransferTestKit.SetContext("t1", "u1", "admin");

    public void Dispose() => BlocksContext.ClearContext();

    private static NodeEntity Node(string id, string type, BsonDocument parameters, string category = "action") => new()
    {
        Id = id,
        Name = id,
        Category = category,
        Type = type,
        Version = "v1",
        Position = new Position { X = 1, Y = 2 },
        Parameters = parameters,
        Settings = new BsonDocument(),
    };

    private static WorkflowEntity Workflow(string id, string name, params NodeEntity[] nodes) => new()
    {
        ItemId = id,
        TenantId = "t1",
        Name = name,
        Description = "secret plan",
        Nodes = [.. nodes],
        Edges = [],
        Settings = new WorkflowSettings(),
        IsPublished = true,
        PublishedVersionId = "v9",
    };

    private void Visible(params WorkflowEntity[] workflows)
    {
        _repo.Setup(r => r.GetVisibleWorkflowIdsAsync("t1", It.IsAny<IReadOnlyCollection<string>?>(), null))
            .ReturnsAsync((string _, IReadOnlyCollection<string>? ids, bool? _) =>
                workflows.Select(w => w.ItemId).Where(id => ids is null || ids.Contains(id)).ToList());
        foreach (var workflow in workflows)
        {
            _repo.Setup(r => r.GetWorkflowAsync("t1", workflow.ItemId)).ReturnsAsync(() => Clone(workflow));
            _repo.Setup(r => r.GetWorkflowForViewAsync("t1", workflow.ItemId)).ReturnsAsync(() => Clone(workflow));
        }
    }

    private static WorkflowEntity Clone(WorkflowEntity w) => new()
    {
        ItemId = w.ItemId,
        TenantId = w.TenantId,
        Name = w.Name,
        Description = w.Description,
        Nodes = w.Nodes.Select(n => new NodeEntity
        {
            Id = n.Id, Name = n.Name, Category = n.Category, Type = n.Type, Version = n.Version, Position = n.Position,
            Parameters = n.Parameters.DeepClone().AsBsonDocument, Settings = n.Settings, PinData = n.PinData,
        }).ToList(),
        Edges = w.Edges,
        Settings = w.Settings,
        IsPublished = w.IsPublished,
        PublishedVersionId = w.PublishedVersionId,
    };

    private WorkflowExportHandler Handler(long maxBytes = 5 * 1024 * 1024) =>
        new(_repo.Object, TransferTestKit.Helper(maxBytes), new FixedTime(TransferTestKit.Now));

    private static TransferExportContext Context(MemoryStream output, params string[] ids) =>
        new("job-1", TransferAreas.Workflow, new JsonObject { ["workflowIds"] = new JsonArray([.. ids.Select(i => (JsonNode)i)]) }, ids.Length, output);

    private static JsonObject Read(MemoryStream output) => JsonNode.Parse(Encoding.UTF8.GetString(output.ToArray()))!.AsObject();

    [Fact]
    public async Task OneWorkflowWritesTheEnvelopeAsync()
    {
        Visible(Workflow("w1", "Order Flow!", Node("n1", "httpRequest", new BsonDocument("url", "https://api.example.com"))));
        using var output = new MemoryStream();

        var outcome = await Handler().RunAsync(Context(output, "w1"), CancellationToken.None);

        outcome.FileName.Should().Be("workflow_export_20261210093000.json");
        outcome.ContentType.Should().Be("application/json");
        outcome.ItemCount.Should().Be(1);
        var file = Read(output);
        file["format"]!.GetValue<string>().Should().Be("blocks.logic.workflow-export");
        file["schemaVersion"]!.GetValue<int>().Should().Be(1);
        file.ContainsKey("contentHash").Should().BeFalse();
        var item = file["items"]![0]!.AsObject();
        item["sourceId"]!.GetValue<string>().Should().Be("w1");
        item["name"]!.GetValue<string>().Should().Be("Order Flow!");
        item.ContainsKey("isPublished").Should().BeFalse();
        item.ContainsKey("publishedVersionId").Should().BeFalse();
        item.ContainsKey("tenantId").Should().BeFalse();
    }

    [Fact]
    public async Task SeveralWorkflowsUseTheSameFileNameAsync()
    {
        Visible(Workflow("w1", "A", Node("n1", "manual", [], "trigger")), Workflow("w2", "B", Node("n1", "manual", [], "trigger")));
        using var output = new MemoryStream();

        var outcome = await Handler().RunAsync(Context(output, "w1", "w2"), CancellationToken.None);

        outcome.FileName.Should().Be("workflow_export_20261210093000.json");
        Read(output)["items"]!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task NeverWritesPinDataClientSecretScheduleItemIdProjectShortKeyAsync()
    {
        var http = Node("n1", "httpRequest", new BsonDocument { { "clientId", "c1" }, { "clientSecret", "s3cr3t-value" }, { "clientCredential_composite", "c1:::s3cr3t-value" } });
        http.PinData = new BsonArray { new BsonDocument("pinned", "pin-value") };
        var schedule = Node("n2", "schedule", new BsonDocument { { "scheduleItemId", "sched-1" }, { "cron", "* * * * *" } }, "trigger");
        var data = Node("n3", "dataAction", new BsonDocument { { "projectShortKey", "psk" }, { "apiBaseUrl", "https://gw" }, { "collectionName", "orders" } });
        Visible(Workflow("w1", "A", http, schedule, data));
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output, "w1"), CancellationToken.None);

        var text = Encoding.UTF8.GetString(output.ToArray());
        text.Should().NotContain("pinData").And.NotContain("pin-value").And.NotContain("s3cr3t-value")
            .And.NotContain("sched-1").And.NotContain("psk").And.NotContain("https://gw");
        text.Should().Contain("orders").And.Contain("c1");
    }

    [Fact]
    public async Task ViewMaskedValueIsClearedInFileAndListedAsClearedWithoutTheStoredValueAsync()
    {
        var stored = Workflow("w1", "A", Node("n1", "manual", [], "trigger"));
        Visible(stored);
        _repo.Setup(r => r.GetWorkflowForViewAsync("t1", "w1")).ReturnsAsync(() =>
        {
            var view = Clone(stored);
            view.Description = null!;
            return view;
        });
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output, "w1"), CancellationToken.None);

        var text = Encoding.UTF8.GetString(output.ToArray());
        text.Should().NotContain("secret plan");
        var masked = Read(output)["maskedValues"]!.AsArray();
        masked.Should().ContainSingle(m => m!["field"]!.GetValue<string>() == "description" && m["kind"]!.GetValue<string>() == "cleared" && m["itemKey"]!.GetValue<string>() == "0");
    }

    [Fact]
    public async Task LiteralCredentialsAreMaskedSecretReferencesKeptAsync()
    {
        var parameters = new BsonDocument
        {
            { "url", "https://user:pa55word@api.example.com/x" },
            { "headers", new BsonDocument { { "Authorization", "Bearer abcdef123456" }, { "X-Api-Key", "{{$VAR.token}}" }, { "Accept", "json" } } },
            { "body", new BsonDocument("password", "hunter22") },
        };
        Visible(Workflow("w1", "A", Node("n1", "httpRequest", parameters)));
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output, "w1"), CancellationToken.None);

        var text = Encoding.UTF8.GetString(output.ToArray());
        text.Should().NotContain("abcdef123456").And.NotContain("pa55word").And.NotContain("hunter22");
        var file = Read(output);
        var p = file["items"]![0]!["nodes"]![0]!["parameters"]!;
        p["headers"]!["X-Api-Key"]!.GetValue<string>().Should().Be("{{$VAR.token}}");
        p["headers"]!["Accept"]!.GetValue<string>().Should().Be("json");
        file["secretNames"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("token");
        file["maskedValues"]!.AsArray().Select(m => m!["field"]!.GetValue<string>()).Should().BeEquivalentTo(
            "nodes[n1].parameters.url", "nodes[n1].parameters.headers.Authorization", "nodes[n1].parameters.body.password");
    }

    public static TheoryData<string, string> CasePairParameters() => new()
    {
        { "httpRequest", """{"httpMethod":"POST","url":"https://api.example.com/x","havebody":true,"haveBody":false,"bodyContentType":"json","body":{"Name":"A","name":"b"}}""" },
        { "httpRequest", """{"httpMethod":"GET","url":"https://api.example.com/x","headers":{"Accept":"json","accept":"xml"},"queryParameters":{"Q":"1","q":"2"}}""" },
        { "proxy", """{"proxyId":"p1","havebody":true,"haveBody":true,"headers":{"Accept":"json","accept":"xml"},"body":{"a":1}}""" },
        { "function", """{"functionId":"f1","headers":{"X-Trace":"1","x-trace":"2"},"queryParameters":{"q":"1"}}""" },
        { "dataAction", """{"operation":"get","schemaName":"Orders","filter":{"Status":"open","status":"x"},"restQueryParams":{"Page":"1","page":"2"}}""" },
        { "sendMail", """{"Template":"welcome","BodyDataContext":{"FirstName":"{{ $json.f }}","firstName":"x"}}""" },
        { "iamUser", """{"operation":"create","payload":{"Email":"a@b.c","email":"d@e.f"}}""" },
        { "notification", """{"OrganizationId":"o1","Payload":{"Title":"a","title":"b"}}""" },
    };

    [Theory]
    [MemberData(nameof(CasePairParameters))]
    public async Task KeysThatDifferOnlyInLetterCaseAreExportedAsStoredAsync(string type, string parametersJson)
    {
        Visible(Workflow("w1", "A", Node("n1", type, BsonDocument.Parse(parametersJson))));
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output, "w1"), CancellationToken.None);

        var exported = Read(output)["items"]![0]!["nodes"]![0]!["parameters"]!;
        JsonNode.DeepEquals(exported, JsonNode.Parse(parametersJson)).Should().BeTrue(exported.ToJsonString());
    }

    [Fact]
    public async Task FormAndMultipartFieldNamesAreKeptOnlyValuesUnderSensitiveNamesMaskedAsync()
    {
        var form = """[{"key":"a","value":"1"},{"key":"token","value":"abc"},{"key":"apiKey","value":"{{$VAR.k}}"}]""";
        var multipart = """[{"key":"f","type":"file","value":"{{ $binary.data }}"},{"key":"password","type":"text","value":"hunter22"}]""";
        Visible(Workflow("w1", "A",
            Node("n1", "httpRequest", BsonDocument.Parse($$"""{"havebody":true,"bodyContentType":"form","body":{{form}}}""")),
            Node("n2", "httpRequest", BsonDocument.Parse($$"""{"havebody":true,"bodyContentType":"multipart","body":{{multipart}}}"""))));
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output, "w1"), CancellationToken.None);

        var file = Read(output);
        var nodes = file["items"]![0]!["nodes"]!.AsArray();
        var formBody = nodes[0]!["parameters"]!["body"]!.AsArray();
        var multipartBody = nodes[1]!["parameters"]!["body"]!.AsArray();
        formBody.Select(r => r!["key"]!.GetValue<string>()).Should().Equal("a", "token", "apiKey");
        formBody.Select(r => r!["value"]!.GetValue<string>()).Should().Equal("1", "***", "{{$VAR.k}}");
        multipartBody.Select(r => r!["key"]!.GetValue<string>()).Should().Equal("f", "password");
        multipartBody.Select(r => r!["value"]!.GetValue<string>()).Should().Equal("{{ $binary.data }}", "***");
        file["maskedValues"]!.AsArray().Select(m => m!["field"]!.GetValue<string>()).Should().BeEquivalentTo(
            "nodes[n1].parameters.body[1].value", "nodes[n2].parameters.body[1].value");
    }

    [Fact]
    public async Task TooLargeThrowsAndWritesNothingAsync()
    {
        Visible(Workflow("w1", "A", Node("n1", "code", new BsonDocument("script", new string('x', 4000)))));
        using var output = new MemoryStream();

        var act = () => Handler(maxBytes: 1000).RunAsync(Context(output, "w1"), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ExportTooLarge);
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task WorkflowNoLongerVisibleThrowsNotFoundAndWritesNothingAsync()
    {
        Visible(Workflow("w1", "A", Node("n1", "manual", [], "trigger")));
        using var output = new MemoryStream();

        var act = () => Handler().RunAsync(Context(output, "w1", "gone"), CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        ex.Code.Should().Be(WorkflowTransferCodes.WorkflowNotFound);
        ex.Status.Should().Be(404);
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task AllExportsEveryVisibleWorkflowAsync()
    {
        Visible(Workflow("w1", "A", Node("n1", "manual", [], "trigger")), Workflow("w2", "B", Node("n1", "manual", [], "trigger")));
        using var output = new MemoryStream();

        var outcome = await Handler().RunAsync(new TransferExportContext("job-1", TransferAreas.Workflow, new JsonObject { ["all"] = true }, 2, output), CancellationToken.None);

        outcome.ItemCount.Should().Be(2);
        _repo.Verify(r => r.GetVisibleWorkflowIdsAsync("t1", null, null), Times.Once);
    }

    [Fact]
    public async Task ReadsRunInTheRequestersContextAsync()
    {
        // C2: the repository's policies see the requester (tenant, user, roles), not a system principal.
        var workflow = Workflow("w1", "A", Node("n1", "manual", [], "trigger"));
        Visible(workflow);
        BlocksContext? seen = null;
        _repo.Setup(r => r.GetWorkflowForViewAsync("t1", "w1")).Callback(() => seen = BlocksContext.GetContext()).ReturnsAsync(() => Clone(workflow));
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output, "w1"), CancellationToken.None);

        seen.Should().NotBeNull();
        seen!.TenantId.Should().Be("t1");
        seen.UserId.Should().Be("u1");
        seen.IsAuthenticated.Should().BeTrue();
        seen.Roles.Should().Contain("admin");
    }
}
