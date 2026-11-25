using System.Reflection;
using Api.Controllers.Data;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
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
        { 400, SchemaImportErrorCode.ContentHashMismatch },
        { 500, "An error occurred." },
    };

    public static TheoryData<int, string> ApplyErrors => new()
    {
        { 400, "File_Id_Is_Required." },
        { 404, SchemaImportErrorCode.FileNotFound },
        { 413, SchemaImportErrorCode.FileTooLarge },
        { 400, SchemaImportErrorCode.InvalidFile },
        { 400, SchemaImportErrorCode.ContentHashMismatch },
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
}
