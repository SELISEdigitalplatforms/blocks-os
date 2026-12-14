using System.Reflection;
using Api.Controllers.Data;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
using DataGateway.Rest.Import;
using Microsoft.AspNetCore.Http;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Api.Tests.Data;

/// <summary>
/// #99 §6.5: the import preview and apply endpoints return the service's status code and body unchanged, for every
/// status of the error list. The service is mocked.
/// </summary>
public class SchemaExchangeControllerTests
{
    private const string Permission = "blocks-data::schema-exchange::import-schemas";

    private readonly Mock<ISchemaImportService> _import = new();
    private readonly SchemaExchangeController _controller;

    public SchemaExchangeControllerTests()
    {
        _controller = new SchemaExchangeController(new Mock<ISchemaExportService>().Object, _import.Object);
    }

    private static ServiceResponse<T> Error<T>(int status, string code, params ValidationFailure[] errors) =>
        new ServiceResponse<T>().SetErrors(errors, status).SetErrorMessage(code);

    public static TheoryData<int, string> PreviewErrors => new()
    {
        { 400, "File_Id_Is_Required." },
        { 404, SchemaImportErrorCode.FileNotFound },
        { 413, SchemaImportErrorCode.FileTooLarge },
        { 400, SchemaImportErrorCode.InvalidFile },
        { 500, "An error occurred." },
    };

    public static TheoryData<int, string> ApplyErrors => new()
    {
        { 400, "File_Id_Is_Required." },
        { 404, SchemaImportErrorCode.FileNotFound },
        { 413, SchemaImportErrorCode.FileTooLarge },
        { 400, SchemaImportErrorCode.InvalidFile },
        { 400, SchemaImportErrorCode.PreviewRequired },
        { 409, SchemaImportErrorCode.FileChanged },
        { 409, SchemaImportErrorCode.SchemaChangedAfterPreview },
        { 400, SchemaImportErrorCode.SelectionInvalid },
        { 400, SchemaImportErrorCode.DependencyNotSelected },
        { 500, "An error occurred." },
    };

    [Fact]
    public async Task Preview_Success_Returns200WithTheReview_AndPassesTheCancellationToken()
    {
        var request = new SchemaImportPreviewRequest { FileId = "f1" };
        var review = new SchemaImportPreview
        {
            Format = "v2", ContentHash = "abc", Options = ["Schema"],
            Rows = [new SchemaImportPreviewRow { SchemaName = "Order", Status = SchemaImportStatus.Changed, CurrentFingerprint = "fp", Requires = ["Customer"] }],
        };
        var response = new ServiceResponse<SchemaImportPreview>().SetSuccess(review);
        using var cancellation = new CancellationTokenSource();
        _import.Setup(s => s.PreviewImportAsync(request, cancellation.Token)).ReturnsAsync(response);

        var result = (ObjectResult)await _controller.PreviewImport(request, cancellation.Token);

        result.StatusCode.Should().Be(200);
        result.Value.Should().BeSameAs(response);
        _import.Verify(s => s.PreviewImportAsync(request, cancellation.Token), Times.Once);
        _import.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(PreviewErrors))]
    public async Task Preview_Error_ReturnsTheServiceStatusAndBody_6_5(int status, string code)
    {
        var response = Error<SchemaImportPreview>(status, code, new ValidationFailure("File", "message"));
        _import.Setup(s => s.PreviewImportAsync(It.IsAny<SchemaImportPreviewRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);

        var result = (ObjectResult)await _controller.PreviewImport(new SchemaImportPreviewRequest { FileId = "f1" }, CancellationToken.None);

        result.StatusCode.Should().Be(status);
        var body = result.Value.Should().BeOfType<ServiceResponse<SchemaImportPreview>>().Subject;
        body.Should().BeSameAs(response);
        body.Message.Should().Be(code);
        body.Errors.Should().ContainSingle(e => e.PropertyName == "File");
    }

    [Fact]
    public async Task Apply_Success_Returns200Acknowledged_H8()
    {
        var request = new ImportSchemaRequest
        {
            FileId = "f1", ContentHash = "abc",
            Items = [new ImportSchemaItem { SchemaName = "Order", ExpectedFingerprint = "fp" }],
        };
        var response = new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = "f1" });
        _import.Setup(s => s.InitiateImportAsync(request)).ReturnsAsync(response);

        var result = (ObjectResult)await _controller.ImportSchemas(request);

        result.StatusCode.Should().Be(200);
        result.Value.Should().BeSameAs(response);
        _import.Verify(s => s.InitiateImportAsync(request), Times.Once);
    }

    [Theory]
    [MemberData(nameof(ApplyErrors))]
    public async Task Apply_Error_ReturnsTheServiceStatusAndBody_6_5(int status, string code)
    {
        var response = Error<ActionResponse>(status, code, new ValidationFailure("Order", code));
        _import.Setup(s => s.InitiateImportAsync(It.IsAny<ImportSchemaRequest>())).ReturnsAsync(response);

        var result = (ObjectResult)await _controller.ImportSchemas(new ImportSchemaRequest { FileId = "f1" });

        result.StatusCode.Should().Be(status);
        var body = result.Value.Should().BeOfType<ServiceResponse<ActionResponse>>().Subject;
        body.Should().BeSameAs(response);
        body.Message.Should().Be(code);
        body.Errors.Should().ContainSingle(e => e.PropertyName == "Order" && e.ErrorMessage == code);
    }

    [Theory]
    [InlineData(nameof(SchemaExchangeController.PreviewImport), "import/preview")]
    [InlineData(nameof(SchemaExchangeController.ImportSchemas), "import")]
    public void PreviewAndApply_ArePostsUnderTheImportPermission_D25(string action, string template)
    {
        var method = typeof(SchemaExchangeController).GetMethod(action)!;

        method.GetCustomAttribute<HttpPostAttribute>()!.Template.Should().Be(template);
        method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName.Should().Be(Permission);
    }

    // #345: the schema data export. The service comes from the action, so the controller's constructor is unchanged.

    public static TheoryData<int, string> DataExportErrors => new()
    {
        { 400, "SCHEMA_NAME_REQUIRED" },
        { 404, "SCHEMA_NOT_FOUND" },
    };

    [Fact]
    public async Task ExportData_Success_Returns200WithTheFileId_AndPassesRequestAndToken_H1()
    {
        var request = new ExportSchemaDataRequest { SchemaName = "Order", MessageCoRelationId = "c1" };
        var response = new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = "f1" });
        var service = new Mock<ISchemaDataExportService>();
        using var cancellation = new CancellationTokenSource();
        service.Setup(s => s.InitiateExportAsync(request, cancellation.Token)).ReturnsAsync(response);

        var result = (ObjectResult)await _controller.ExportSchemaData(request, service.Object, cancellation.Token);

        result.StatusCode.Should().Be(200);
        result.Value.Should().BeSameAs(response);
        service.Verify(s => s.InitiateExportAsync(request, cancellation.Token), Times.Once);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(DataExportErrors))]
    public async Task ExportData_Error_ReturnsTheServiceStatusAndCode_C2_C3(int status, string code)
    {
        var response = new ServiceResponse<ActionResponse>().SetErrorMessage(code).SetHttpStatusCode(status);
        var service = new Mock<ISchemaDataExportService>();
        service.Setup(s => s.InitiateExportAsync(It.IsAny<ExportSchemaDataRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);

        var result = (ObjectResult)await _controller.ExportSchemaData(new ExportSchemaDataRequest { SchemaName = "x" }, service.Object, CancellationToken.None);

        result.StatusCode.Should().Be(status);
        var body = result.Value.Should().BeOfType<ServiceResponse<ActionResponse>>().Subject;
        body.IsSuccess.Should().BeFalse();
        body.Message.Should().Be(code);
    }

    [Fact]
    public void ExportData_IsAPostUnderItsOwnPermission_WithTheBodyAndAnInjectedService_C1()
    {
        var method = typeof(SchemaExchangeController).GetMethod(nameof(SchemaExchangeController.ExportSchemaData))!;

        method.GetCustomAttribute<HttpPostAttribute>()!.Template.Should().Be("export-data");
        method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName.Should().Be("blocks-data::schema-exchange::export-data");
        var parameters = method.GetParameters();
        parameters[0].GetCustomAttribute<FromBodyAttribute>().Should().NotBeNull();
        parameters[1].GetCustomAttribute<FromServicesAttribute>().Should().NotBeNull();
        typeof(SchemaExchangeController).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Select(p => p.ParameterType).Should().Equal(typeof(ISchemaExportService), typeof(ISchemaImportService));
    }

    [Fact]
    public async Task ImportData_ReturnsTheServiceStatusAndBody_AndPassesTheHttpContextBodyAndToken_385()
    {
        var request = new ImportDataRequest { SchemaName = "Product", FileId = "f-1", MessageCoRelationId = "c-1" };
        var response = new ServiceResponse<ActionResponse>().SetErrors([], 403).SetErrorMessage("IMPORT_NOT_ALLOWED");
        var http = new DefaultHttpContext();
        _controller.ControllerContext = new ControllerContext { HttpContext = http };
        var service = new Mock<IDataImportRequestService>();
        using var cancellation = new CancellationTokenSource();
        service.Setup(s => s.QueueAsync(http, request, cancellation.Token)).ReturnsAsync(response);

        var result = (ObjectResult)await _controller.ImportData(request, service.Object, cancellation.Token);

        result.StatusCode.Should().Be(403);
        result.Value.Should().BeSameAs(response);
        service.Verify(s => s.QueueAsync(http, request, cancellation.Token), Times.Once);
    }

    [Fact]
    public void ImportData_IsAnAnonymousPost_WithoutProtectedEndPoint_WithTheBodyAndAnInjectedService_385()
    {
        var method = typeof(SchemaExchangeController).GetMethod(nameof(SchemaExchangeController.ImportData))!;

        method.GetCustomAttribute<HttpPostAttribute>()!.Template.Should().Be("import-data");
        method.GetCustomAttribute<ProtectedEndPointAttribute>().Should().BeNull("anyone who can open the Data tab may import; the service checks the caller");
        var parameters = method.GetParameters();
        parameters[0].GetCustomAttribute<FromBodyAttribute>()!.EmptyBodyBehavior.Should().Be(Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow);
        parameters[1].GetCustomAttribute<FromServicesAttribute>().Should().NotBeNull();
    }
}
