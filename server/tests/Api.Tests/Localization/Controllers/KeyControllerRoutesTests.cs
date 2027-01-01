using System.Reflection;
using System.Text.Json;
using Api.Controllers.Localization;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Api.Tests.Localization.Controllers;

/// <summary>
/// Controller-side tests that lived inside domain-service test files at the cut-off (<c>DuplicateKeyHandlingTests</c>,
/// <c>UilmContentMigrationTests</c>): they need <see cref="KeyController"/>, so they moved here with the controllers.
/// </summary>
public class KeyControllerRoutesTests
{
    private static string? Permission(string action) =>
        typeof(KeyController).GetMethod(action)!.CustomAttributes
            .SingleOrDefault(a => a.AttributeType.Name == "ProtectedEndPointAttribute")?
            .ConstructorArguments[0].Value as string;

    [Fact]
    public void The_summary_route_needs_the_same_permission_as_the_key_list()
    {
        Permission(nameof(KeyController.GetDuplicateSummary)).Should().Be("blocks-localization::key::gets");
        Permission(nameof(KeyController.Gets)).Should().Be("blocks-localization::key::gets");
    }

    [Fact]
    public void Enforcing_uniqueness_needs_the_bulk_delete_permission()
    {
        Permission(nameof(KeyController.EnforceUniqueness)).Should().Be("blocks-localization::key::deletekeys");
    }

    [Fact]
    public void The_summary_is_a_get_and_enforcement_is_a_post()
    {
        typeof(KeyController).GetMethod(nameof(KeyController.GetDuplicateSummary))!
            .GetCustomAttribute<HttpGetAttribute>().Should().NotBeNull();
        typeof(KeyController).GetMethod(nameof(KeyController.EnforceUniqueness))!
            .GetCustomAttribute<HttpPostAttribute>().Should().NotBeNull();
    }

    [Theory]
    [InlineData(nameof(KeyController.UilmImportReviewAsync), "UilmImportReview")]
    [InlineData(nameof(KeyController.UilmImportOpenReviewAsync), "UilmImportOpenReview")]
    [InlineData(nameof(KeyController.UilmImportCancelReviewAsync), "UilmImportCancelReview")]
    [InlineData(nameof(KeyController.UilmImportPreviewAsync), "UilmImportPreview")]
    public void Issue305_the_review_routes_are_posts_with_the_import_permission(string method, string action)
    {
        var info = typeof(KeyController).GetMethod(method)!;
        info.GetCustomAttribute<ActionNameAttribute>()!.Name.Should().Be(action);
        info.GetCustomAttribute<HttpPostAttribute>().Should().NotBeNull();
        Permission(method).Should().Be("blocks-localization::key::uilmimport");
    }

    [Fact]
    public async Task Maintenance_endpoint_passes_the_bodys_task_6_5()
    {
        var queue = new Mock<IUilmMaintenanceQueue>();
        var controller = new KeyController(Mock.Of<IKeyManagementService>(),
            Mock.Of<IValidator<TranslateBlocksLanguageKeyRequest>>(), Mock.Of<IValidator<TranslateBlocksLanguageKeysRequest>>(),
            new GetKeysRequestValidator(), new DeleteKeysRequestValidator(), Mock.Of<global::Localization.DomainService.Services.Import.IUilmImportReviewService>(), new GetKeyTimelineRequestValidator(), new GetLocalizationTimelineRequestValidator(), new GetTimelineByOperationIdRequestValidator())
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

        var result = await controller.RunUilmMaintenance(new RunUilmMaintenanceRequest { Task = "uilm-restore-content" }, queue.Object);

        result.Should().BeOfType<OkObjectResult>();
        queue.Verify(q => q.QueueForCurrentTenantAsync("uilm-restore-content"), Times.Once);
        JsonSerializer.Deserialize<RunUilmMaintenanceRequest>("{\"task\":\"x\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Task.Should().Be("x");
    }
}
