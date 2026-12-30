using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Controllers.Logic;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Mvc;
using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Organizations;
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
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Transfer;

namespace Api.Tests.Logic.Controllers;

/// <summary>The four transfer actions of SchedulerController (spec #285 6.3-6.6, 12), with mocked jobs and repository.</summary>
public sealed class SchedulerTransferControllerTests : IDisposable
{
    private readonly Mock<IScheduleRepository> _repo = new(MockBehavior.Strict);
    private readonly Mock<IDataTransferJobService> _jobs = new(MockBehavior.Strict);
    private readonly Mock<IOrganizationReader> _organizations = new(MockBehavior.Strict);
    private readonly DataTransferHelper _helper = new(
        Options.Create(new DataTransferOptions { MaxImportFileBytes = 1024 }),
        Mock.Of<ISecretService>(),
        Mock.Of<ITenants>(),
        TimeProvider.System,
        NullLogger<DataTransferHelper>.Instance);

    private readonly SchedulerController _controller = new(Mock.Of<IScheduleService>());

    public SchedulerTransferControllerTests() => TestBlocksContext.Set("tenant-abc");

    public void Dispose() => TestBlocksContext.Clear();

    private ScheduleTransferService Service() => new(_repo.Object, _helper, _jobs.Object, _organizations.Object);

    private static JsonObject Item() => new()
    {
        ["name"] = "A",
        ["cronExpression"] = "0 2 * * *",
        ["webhook"] = new JsonObject { ["url"] = "https://example.com/hook" },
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
    public async Task StartScheduleExportAnswersTheJobAsync()
    {
        var schedule = new Blocks.Genesis.Entities.Logic.Schedule { ItemId = "s1", Name = "A" };
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>())).ReturnsAsync(new ScheduleExportRead([schedule], [schedule]));
        _jobs.Setup(j => j.StartExportAsync(It.Is<StartExportJob>(s => s.Area == TransferAreas.Scheduler), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataTransferJobStarted("job-1", TransferStatuses.Queued));

        var result = await _controller.StartScheduleExport(new StartScheduleExportRequestDto { ItemIds = ["s1"] }, Service(), CancellationToken.None);

        Json(result).Should().Be("{\"jobId\":\"job-1\",\"status\":\"Queued\"}");
    }

    [Fact]
    public async Task StartScheduleExportOfAMissingIdIs400ScheduleNotFoundAsync()
    {
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>())).ReturnsAsync(new ScheduleExportRead([], []));

        var act = () => _controller.StartScheduleExport(new StartScheduleExportRequestDto { ItemIds = ["gone"] }, Service(), CancellationToken.None);

        Filter((await act.Should().ThrowAsync<DataTransferException>()).Which).Should().Be((400, ScheduleTransferCodes.ScheduleNotFound));
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheImportActionsCallTheSharedServiceWithTheSchedulerAreaAsync()
    {
        var imports = new Mock<ITransferImportService>(MockBehavior.Strict);
        imports.Setup(i => i.CreateUploadAsync(TransferAreas.Scheduler, It.IsAny<TransferUploadRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TransferUpload { FileId = "f1", UploadUrl = "https://u" });
        imports.Setup(i => i.PreviewAsync(TransferAreas.Scheduler, It.Is<TransferPreviewRequest>(r => r.FileId == "f1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TransferImportPreview { FileId = "f1", ContentHash = "h" });
        imports.Setup(i => i.StartApplyAsync(TransferAreas.Scheduler, It.Is<TransferApplyRequest>(r => r.ContentHash == "h"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataTransferJobStarted("job-2", TransferStatuses.Queued));

        Json(await _controller.ScheduleImportUploadUrl(new TransferUploadRequest { FileName = "s.json", Size = 10 }, imports.Object, CancellationToken.None))
            .Should().Contain("\"fileId\":\"f1\"");
        Json(await _controller.PreviewScheduleImport(new TransferPreviewRequest { FileId = "f1" }, imports.Object, CancellationToken.None))
            .Should().Contain("\"contentHash\":\"h\"");
        Json(await _controller.ApplyScheduleImport(new TransferApplyRequest { FileId = "f1", ContentHash = "h" }, imports.Object, CancellationToken.None))
            .Should().Be("{\"jobId\":\"job-2\",\"status\":\"Queued\"}");
    }

    [Fact]
    public void TheRetiredFileReadIsPreviewRequired()
    {
        var act = () => _controller.ReadScheduleImportFile();

        Filter(act.Should().Throw<DataTransferException>().Which).Should().Be((400, ScheduleTransferCodes.PreviewRequired));
    }

    [Fact]
    public void TheTransferActionsHaveTheS1FilterAndBodyLimits()
    {
        foreach (var action in new[] { "StartScheduleExport", "ScheduleImportUploadUrl", "PreviewScheduleImport", "ApplyScheduleImport" })
        {
            var method = typeof(SchedulerController).GetMethod(action)!;
            method.GetCustomAttributes(typeof(DataTransferErrorFilterAttribute), false).Should().ContainSingle();
            method.GetCustomAttributes(typeof(DataTransferRequestSizeLimitAttribute), false).Should().ContainSingle();
        }
    }

    [Fact]
    public void AddSchedulerServicesRegistersTheTransferServiceAndTheOrganizationReader()
    {
        var services = new ServiceCollection();

        global::Scheduler.DomainService.Utils.ApplicationServiceCollectionExtensions.AddSchedulerServices(services);

        services.Should().ContainSingle(d => d.ServiceType == typeof(IScheduleTransferService)).Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Should().ContainSingle(d => d.ServiceType == typeof(IOrganizationReader)).Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
    }
}
