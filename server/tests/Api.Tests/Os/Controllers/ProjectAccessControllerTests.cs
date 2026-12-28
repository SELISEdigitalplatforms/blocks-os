using System.Reflection;
using Api.Controllers.Os;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.Access;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Access.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Api.Tests.Os.Controllers;

/// <summary>SPEC36 §6.3/§6.4: the two owner-only endpoints of <see cref="ProjectAccessController"/>.</summary>
public class ProjectAccessControllerTests
{
    private readonly Mock<IProjectAccessService> _service = new();

    private ProjectAccessController Controller() => new(_service.Object)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
    };

    [Theory]
    [InlineData(nameof(ProjectAccessController.Features))]
    [InlineData(nameof(ProjectAccessController.Save))]
    [InlineData(nameof(ProjectAccessController.History))]
    public void The_endpoints_are_owner_only_console_endpoints_C1(string action)
    {
        var method = typeof(ProjectAccessController).GetMethod(action)!;

        method.GetCustomAttribute<ProjectPolicyAttribute>()!.OwnerOnly.Should().BeTrue();
        method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName.Should().Be("blocks-os::people::save-access-policy");
        method.GetCustomAttribute<RootConsoleApiAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task Features_answers_200_with_the_list()
    {
        _service.Setup(s => s.GetFeaturesAsync("g1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetProjectFeaturesResponse { IsSuccess = true, Features = [new ProjectFeatureItem { Id = "secrets" }] });

        var result = await Controller().Features(new GetProjectFeaturesRequest { ProjectGroupId = "g1" });

        result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<GetProjectFeaturesResponse>()
            .Which.Features.Should().ContainSingle(f => f.Id == "secrets");
    }

    [Fact]
    public async Task Features_answers_400_on_an_error()
    {
        _service.Setup(s => s.GetFeaturesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetProjectFeaturesResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["property_missing"] = "x" } });

        (await Controller().Features(new GetProjectFeaturesRequest())).Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task Save_answers_200_with_the_stored_values_and_400_on_an_error_C2()
    {
        var request = new SaveProjectAccessRequest { ProjectGroupId = "g1", UserId = "u1", Environments = new() { ["t-dev"] = ["*"] } };
        _service.Setup(s => s.SaveProjectAccessAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SaveProjectAccessResponse { IsSuccess = true, Environments = new() { ["t-dev"] = ["*"] } });

        (await Controller().Save(request)).Should().BeOfType<OkObjectResult>();

        _service.Setup(s => s.SaveProjectAccessAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SaveProjectAccessResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["unknown_operation"] = "secrets::fly" } });

        (await Controller().Save(request)).Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public void History_is_a_get_and_nothing_changes_or_deletes_an_entry_SPEC38()
    {
        typeof(ProjectAccessController).GetMethod(nameof(ProjectAccessController.History))!
            .GetCustomAttribute<HttpGetAttribute>().Should().NotBeNull();
        typeof(ProjectAccessController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => m.Name).Should().BeEquivalentTo(["Features", "Save", "History"]);
    }

    [Fact]
    public async Task History_answers_200_with_the_entries_SPEC38_H1()
    {
        var request = new GetProjectAccessHistoryRequest { ProjectGroupId = "g1", Page = 1 };
        _service.Setup(s => s.GetHistoryAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetProjectAccessHistoryResponse { IsSuccess = true, TotalCount = 7, Changes = [new ProjectAccessHistoryEntry { ItemId = "a1" }] });

        var result = await Controller().History(request);

        var body = result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<GetProjectAccessHistoryResponse>().Subject;
        body.TotalCount.Should().Be(7);
        body.Changes.Should().ContainSingle(c => c.ItemId == "a1");
    }

    [Theory]
    [InlineData("property_missing")]
    [InlineData("invalid_filter")]
    public async Task History_answers_400_on_a_refused_query_SPEC38_C6(string code)
    {
        _service.Setup(s => s.GetHistoryAsync(It.IsAny<GetProjectAccessHistoryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetProjectAccessHistoryResponse { IsSuccess = false, Errors = new Dictionary<string, string> { [code] = "x" } });

        var result = await Controller().History(new GetProjectAccessHistoryRequest());

        result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<GetProjectAccessHistoryResponse>()
            .Which.Errors.Should().ContainKey(code);
    }
}
