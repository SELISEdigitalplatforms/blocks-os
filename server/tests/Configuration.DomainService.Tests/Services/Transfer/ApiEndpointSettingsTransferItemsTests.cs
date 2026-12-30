using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis;
using Cloud.DomainService.Requests;
using Cloud.DomainService.Responses;
using Cloud.DomainService.Services;
using Configuration.DomainService.ApiEndpoints.Transfer;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>API endpoint settings in a transfer file (story #258): update only, keyed by resource, only the two switches.</summary>
public sealed class ApiEndpointSettingsTransferItemsTests
{
    private readonly Mock<IApiEndpointConfigService> _endpoints = new();
    private readonly List<UpdateApiEndpointConfigRequest> _updated = [];

    public ApiEndpointSettingsTransferItemsTests()
    {
        var here = new List<ApiEndpointConfigResponse>
        {
            new() { ItemId = "p1", Resource = "blocks-os::storage::gets", Name = "x", IsCaptchaRequired = true, IsBuiltIn = true },
            new() { ItemId = "p2", Resource = "blocks-os::storage::mutate", IsMFARequired = true },
        };
        _endpoints.Setup(e => e.GetListAsync(It.IsAny<GetApiEndpointConfigsRequest>()))
            .ReturnsAsync((GetApiEndpointConfigsRequest r) => new GetApiEndpointConfigsResponse
            {
                Data = here.Skip(r.Page * r.PageSize).Take(r.PageSize).AsQueryable(),
                TotalCount = here.Count,
                Page = r.Page,
                PageSize = r.PageSize,
            });
        _endpoints.Setup(e => e.UpdateAsync(It.IsAny<UpdateApiEndpointConfigRequest>()))
            .Callback<UpdateApiEndpointConfigRequest>(_updated.Add)
            .ReturnsAsync(new BaseResponse { IsSuccess = true });
    }

    private ApiEndpointSettingsTransferItems Sut() => new(_endpoints.Object);

    [Fact]
    public void The_area_is_update_only()
    {
        new ApiEndpointSettingsTransferArea().Kind.Should().Be(TransferAreaKind.UpdateOnly);
    }

    [Fact]
    public async Task Export_writes_the_resource_and_the_two_switches()
    {
        var items = await Sut().ExportAsync(["p2", "p1"], CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"resource":"blocks-os::storage::mutate","captchaRequired":false,"mfaRequired":true}""",
            """{"resource":"blocks-os::storage::gets","captchaRequired":true,"mfaRequired":false}""");
    }

    [Fact]
    public async Task An_endpoint_not_here_is_blocked_not_found_here()
    {
        var sut = Sut();
        var found = (await sut.FindAsync(["blocks-os::storage::gets"], CancellationToken.None))[0];
        var reviews = new List<TransferItemReview>
        {
            new(0, new JsonObject { ["resource"] = "blocks-os::storage::gets" }, "blocks-os::storage::gets", found),
            new(1, new JsonObject { ["resource"] = "other::x::y" }, "other::x::y", null),
        };

        await sut.CheckAsync(reviews, CancellationToken.None);

        found.BuiltIn.Should().BeFalse();
        reviews[0].IsBlocked.Should().BeFalse();
        reviews[1].BlockedCode.Should().Be(DataTransferCodes.NotFoundHere);
    }

    [Fact]
    public async Task Update_sets_only_the_two_switches_of_the_endpoint_here()
    {
        var found = (await Sut().FindAsync(["BLOCKS-OS::STORAGE::MUTATE"], CancellationToken.None))[0];

        await Sut().UpdateAsync(found, new JsonObject { ["resource"] = "blocks-os::storage::mutate", ["captchaRequired"] = true, ["mfaRequired"] = false }, CancellationToken.None);

        var saved = _updated.Should().ContainSingle().Subject;
        saved.ItemId.Should().Be("p2");
        saved.IsCaptchaRequired.Should().BeTrue();
        saved.IsMfaRequired.Should().BeFalse();
    }

    [Fact]
    public async Task Create_is_never_done()
    {
        var act = () => Sut().CreateAsync(new JsonObject { ["resource"] = "x" }, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.NotFoundHere);
    }
}
