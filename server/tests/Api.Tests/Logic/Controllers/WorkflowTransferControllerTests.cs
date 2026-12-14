using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Controllers.Logic;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Mvc;
using Blocks.Genesis;
using Blocks.Secrets;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Transfer;

namespace Api.Tests.Logic.Controllers;

/// <summary>The four transfer actions of WorkflowController (spec #284 6.2-6.5, 12.2), with mocked jobs and target.</summary>
public sealed class WorkflowTransferControllerTests : IDisposable
{
    private readonly Mock<IWorkflowRepository> _repo = new(MockBehavior.Strict);
    private readonly Mock<IDataTransferJobService> _jobs = new(MockBehavior.Strict);
    private readonly Mock<IWorkflowImportTargetReader> _reader = new(MockBehavior.Strict);
    private readonly DataTransferHelper _helper = new(
        Options.Create(new DataTransferOptions { MaxImportFileBytes = 1024 }),
        Mock.Of<ISecretService>(),
        Mock.Of<ITenants>(),
        TimeProvider.System,
        NullLogger<DataTransferHelper>.Instance);

    private readonly WorkflowController _controller = new(
        Mock.Of<IWorkflowService>(),
        Mock.Of<IWorkflowVersionService>(),
        Mock.Of<IWorkflowExecutionService>(),
        Mock.Of<IExecutionLogService>());

    public WorkflowTransferControllerTests() => TestBlocksContext.Set("tenant-abc");

    public void Dispose() => TestBlocksContext.Clear();

    private WorkflowImportPreviewService ImportService() => new(_helper, new WorkflowImportFieldRules(_reader.Object, _helper), _jobs.Object);

    private static JsonObject Item() => new()
    {
        ["name"] = "A",
        ["settings"] = new JsonObject(),
        ["nodes"] = new JsonArray(new JsonObject
        {
            ["id"] = "n1", ["name"] = "n1", ["category"] = "trigger", ["type"] = "manual", ["version"] = "v2",
            ["position"] = new JsonObject { ["x"] = 0, ["y"] = 0 }, ["parameters"] = new JsonObject(),
        }),
        ["edges"] = new JsonArray(),
    };

    private static string Json(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        return JsonSerializer.Serialize(json.Value, (JsonSerializerOptions)json.SerializerSettings!);
    }

    private static (int? Status, string Code) Filter(Exception exception)
    {
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(Options.Create(new DataTransferOptions())).BuildServiceProvider(),
        };
        var context = new ExceptionContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []) { Exception = exception };
        new DataTransferErrorFilterAttribute().OnException(context);
        var result = context.Result.Should().BeOfType<JsonResult>().Subject;
        using var body = JsonDocument.Parse(JsonSerializer.Serialize(result.Value, (JsonSerializerOptions)result.SerializerSettings!));
        return (result.StatusCode, body.RootElement.GetProperty("code").GetString()!);
    }

    [Fact]
    public async Task ExportStartsTheJobAndAnswersItsIdAsync()
    {
        _repo.Setup(r => r.GetVisibleWorkflowIdsAsync("tenant-abc", It.IsAny<IReadOnlyCollection<string>>(), null)).ReturnsAsync(["w1"]);
        _jobs.Setup(j => j.StartExportAsync(It.Is<StartExportJob>(s => s.Area == TransferAreas.Workflow), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataTransferJobStarted("job-1", "queued"));

        var result = await _controller.Export(new WorkflowExportRequest { WorkflowIds = ["w1"] }, new WorkflowExportService(_repo.Object, _jobs.Object, _helper), CancellationToken.None);

        Json(result).Should().Be("{\"exportId\":\"job-1\",\"status\":\"queued\",\"itemCount\":1}");
    }

    [Fact]
    public async Task ImportApplyUnknownOrRepeatedKeyIsInvalidChoicesAndStartsNoJobAsync()
    {
        foreach (var rows in new List<ImportRowChoice[]>
        {
            new[] { new ImportRowChoice { Key = "7", Action = ImportRowChoice.ActionCreate } },
            new[] { new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate }, new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate } },
        })
        {
            var act = () => _controller.ImportApply(new ImportApplyRequest<JsonObject> { Items = [Item()], Rows = rows }, ImportService(), CancellationToken.None);

            var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
            Filter(ex).Should().Be((400, DataTransferCodes.InvalidChoices));
        }

        _jobs.VerifyNoOtherCalls();
        _reader.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ImportApplyValidChoicesStartTheImportJobAsync()
    {
        _jobs.Setup(j => j.StartImportAsync(It.Is<StartImportJob>(s => s.Area == TransferAreas.Workflow && s.Items.Count == 1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataTransferJobStarted("job-2", "queued"));

        var result = await _controller.ImportApply(
            new ImportApplyRequest<JsonObject> { Items = [Item()], Rows = [new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate }] },
            ImportService(),
            CancellationToken.None);

        Json(result).Should().Be("{\"importId\":\"job-2\",\"status\":\"queued\",\"itemCount\":1}");
        _reader.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ImportReadTooLargeFileIs413Async()
    {
        var bytes = Encoding.UTF8.GetBytes(new string(' ', 2048));
        var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "w.json");

        var act = () => _controller.ImportRead(file, ImportService(), CancellationToken.None);

        Filter((await act.Should().ThrowAsync<DataTransferException>()).Which).Should().Be((413, DataTransferCodes.FileTooLarge));
    }

    [Fact]
    public async Task ImportPreviewWithoutItemsIsNoItemsAsync()
    {
        var act = () => _controller.ImportPreview(new ImportPreviewRequest<JsonObject>(), ImportService(), CancellationToken.None);

        Filter((await act.Should().ThrowAsync<DataTransferException>()).Which).Should().Be((400, DataTransferCodes.NoItems));
        _reader.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ImportReadAnswersTheItemsAsync()
    {
        var file = new JsonObject
        {
            ["format"] = WorkflowTransferFormat.Name, ["schemaVersion"] = 1, ["exportedAt"] = "2026-12-01T00:00:00Z",
            ["items"] = new JsonArray(Item()), ["secretNames"] = new JsonArray(), ["maskedValues"] = new JsonArray(),
        };
        var bytes = Encoding.UTF8.GetBytes(file.ToJsonString());

        var result = await _controller.ImportRead(new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "w.json"), ImportService(), CancellationToken.None);

        using var body = JsonDocument.Parse(Json(result));
        body.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
        body.RootElement.GetProperty("format").GetString().Should().Be(WorkflowTransferFormat.Name);
    }
}
