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
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>(), 200)).ReturnsAsync(new ScheduleExportRead([schedule], [schedule]));
        _jobs.Setup(j => j.StartExportAsync(It.Is<StartExportJob>(s => s.Area == TransferAreas.Scheduler), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataTransferJobStarted("job-1", TransferStatuses.Queued));

        var result = await _controller.StartScheduleExport(new StartScheduleExportRequestDto { ItemIds = ["s1"] }, Service(), CancellationToken.None);

        Json(result).Should().Be("{\"jobId\":\"job-1\",\"status\":\"Queued\"}");
    }

    [Fact]
    public async Task StartScheduleExportOfAMissingIdIs400ScheduleNotFoundAsync()
    {
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>(), 200)).ReturnsAsync(new ScheduleExportRead([], []));

        var act = () => _controller.StartScheduleExport(new StartScheduleExportRequestDto { ItemIds = ["gone"] }, Service(), CancellationToken.None);

        Filter((await act.Should().ThrowAsync<DataTransferException>()).Which).Should().Be((400, ScheduleTransferCodes.ScheduleNotFound));
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ApplyScheduleImportUnknownKeyIsInvalidChoicesAndStartsNoJobAsync()
    {
        var act = () => _controller.ApplyScheduleImport(
            new ImportApplyRequest<JsonObject> { Items = [Item()], Rows = [new ImportRowChoice { Key = "5", Action = ImportRowChoice.ActionCreate }] },
            Service(),
            CancellationToken.None);

        Filter((await act.Should().ThrowAsync<DataTransferException>()).Which).Should().Be((400, DataTransferCodes.InvalidChoices));
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ApplyScheduleImportStartsOneImportJobWithoutReadingSchedulesAsync()
    {
        _jobs.Setup(j => j.StartImportAsync(It.Is<StartImportJob>(s => s.Area == TransferAreas.Scheduler && s.Items.Count == 1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataTransferJobStarted("job-2", TransferStatuses.Queued));

        var result = await _controller.ApplyScheduleImport(
            new ImportApplyRequest<JsonObject> { Items = [Item()], Rows = [new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate }] },
            Service(),
            CancellationToken.None);

        Json(result).Should().Be("{\"jobId\":\"job-2\",\"status\":\"Queued\"}");
        _jobs.Verify(j => j.StartImportAsync(It.IsAny<StartImportJob>(), It.IsAny<CancellationToken>()), Times.Once);
        _repo.VerifyNoOtherCalls();
        _organizations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReadScheduleImportFileTooLargeIs413Async()
    {
        var bytes = Encoding.UTF8.GetBytes(new string(' ', 2048));
        var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "s.json");

        var act = () => _controller.ReadScheduleImportFile(file, Service(), CancellationToken.None);

        Filter((await act.Should().ThrowAsync<DataTransferException>()).Which).Should().Be((413, DataTransferCodes.FileTooLarge));
    }

    [Fact]
    public async Task PreviewScheduleImportWithoutItemsIsNoItemsAsync()
    {
        var act = () => _controller.PreviewScheduleImport(new ImportPreviewRequest<JsonObject>(), Service(), CancellationToken.None);

        Filter((await act.Should().ThrowAsync<DataTransferException>()).Which).Should().Be((400, DataTransferCodes.NoItems));
        _repo.VerifyNoOtherCalls();
    }

    [Fact]
    public void TheTransferActionsHaveTheS1FilterAndBodyLimits()
    {
        foreach (var action in new[] { "StartScheduleExport", "ReadScheduleImportFile", "PreviewScheduleImport", "ApplyScheduleImport" })
        {
            var method = typeof(SchedulerController).GetMethod(action)!;
            method.GetCustomAttributes(typeof(DataTransferErrorFilterAttribute), false).Should().ContainSingle();
            var limit = method.GetCustomAttributes(typeof(DataTransferRequestSizeLimitAttribute), false).Should().ContainSingle().Subject.As<DataTransferRequestSizeLimitAttribute>();
            limit.Multipart.Should().Be(action == "ReadScheduleImportFile");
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
