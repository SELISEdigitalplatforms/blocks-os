using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Controllers.Logic;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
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

        var result = await _controller.Export(new WorkflowExportRequest { WorkflowIds = ["w1"] }, new WorkflowExportService(_repo.Object, _jobs.Object), CancellationToken.None);

        Json(result).Should().Be("{\"exportId\":\"job-1\",\"status\":\"queued\",\"itemCount\":1}");
    }

    [Fact]
    public async Task TheImportActionsCallTheSharedServiceWithTheWorkflowAreaAsync()
    {
        var imports = new Mock<ITransferImportService>(MockBehavior.Strict);
        imports.Setup(i => i.CreateUploadAsync(TransferAreas.Workflow, It.IsAny<TransferUploadRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TransferUpload { FileId = "f1", UploadUrl = "https://u" });
        imports.Setup(i => i.PreviewAsync(TransferAreas.Workflow, It.Is<TransferPreviewRequest>(r => r.FileId == "f1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TransferImportPreview { FileId = "f1", ContentHash = "h" });
        imports.Setup(i => i.StartApplyAsync(TransferAreas.Workflow, It.Is<TransferApplyRequest>(r => r.ContentHash == "h"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataTransferJobStarted("job-2", "Queued"));

        Json(await _controller.ImportUploadUrl(new TransferUploadRequest { FileName = "w.json", Size = 10 }, imports.Object, CancellationToken.None))
            .Should().Contain("\"uploadUrl\":\"https://u\"");
        Json(await _controller.ImportPreview(new TransferPreviewRequest { FileId = "f1" }, imports.Object, CancellationToken.None))
            .Should().Contain("\"fileId\":\"f1\"");
        Json(await _controller.ImportApply(new TransferApplyRequest { FileId = "f1", ContentHash = "h" }, imports.Object, CancellationToken.None))
            .Should().Be("{\"jobId\":\"job-2\",\"status\":\"Queued\"}");
    }

    [Fact]
    public void TheRetiredFileReadIsPreviewRequired()
    {
        var act = () => _controller.ImportRead();

        Filter(act.Should().Throw<DataTransferException>().Which).Should().Be((400, WorkflowTransferCodes.PreviewRequired));
    }
}
