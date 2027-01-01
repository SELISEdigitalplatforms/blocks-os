using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Validation;
using FluentAssertions;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Validation
{
    /// <summary>SPEC42: the resources rule of KeyValidator (finding 1) and the timeline request validators (finding 5, D2).</summary>
    public class KeySpec42ValidatorTests
    {
        private readonly KeyValidator _keyValidator = new(new Mock<IKeyRepository>().Object);

        private static Key FullSave(Resource[]? resources, bool? glossaryIdsOnly = null) => new()
        {
            KeyName = "greeting",
            ModuleId = "module-1",
            Resources = resources!,
            GlossaryIdsOnly = glossaryIdsOnly,
        };

        // ---- H1, H2, C1 ----

        public static IEnumerable<object[]> AcceptedResources() => new[]
        {
            new object[] { Array.Empty<Resource>() },
            new object[] { new[] { new Resource { Culture = "en-US", Value = "Hello" }, new Resource { Culture = "de-DE", Value = null! } } },
            new object[] { new[] { new Resource { Culture = "en-US", Value = "" } } },
        };

        [Theory]
        [MemberData(nameof(AcceptedResources))]
        public async Task H1_valid_resources_are_accepted_including_empty_arrays_and_empty_values(Resource[] resources)
        {
            (await _keyValidator.ValidateAsync(FullSave(resources))).IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task H2_a_tag_only_save_with_null_resources_is_exempt()
        {
            (await _keyValidator.ValidateAsync(FullSave(null, glossaryIdsOnly: true))).IsValid.Should().BeTrue();
        }

        public static IEnumerable<object?[]> RefusedResources() => new[]
        {
            new object?[] { null, "Resources is required." },
            new object?[] { new Resource[] { null! }, "Resources must not contain empty entries." },
            new object?[] { new[] { new Resource { Culture = " ", Value = "x" } }, "Each resource needs a Culture." },
            new object?[] { new[] { new Resource { Culture = null!, Value = "x" } }, "Each resource needs a Culture." },
            new object?[] { new[] { new Resource { Culture = "en-US", Value = "x" }, new Resource { Culture = "EN-us", Value = "y" } }, "Resources must not repeat a culture." },
        };

        [Theory]
        [MemberData(nameof(RefusedResources))]
        public async Task C1_malformed_resources_are_refused_with_the_exact_message(Resource[]? resources, string message)
        {
            var result = await _keyValidator.ValidateAsync(FullSave(resources));

            result.IsValid.Should().BeFalse();
            result.Errors.Should().ContainSingle(e => e.PropertyName == "Resources" && e.ErrorMessage == message);
        }

        // ---- C8, C9, C11, H10, H11 ----

        [Theory]
        [InlineData(1, 1)]
        [InlineData(100, 1)]
        [InlineData(10, 500)]
        public void H10_paging_inside_the_limits_is_accepted(int pageSize, int pageNumber)
        {
            new GetKeyTimelineRequestValidator().Validate(new GetKeyTimelineRequest { PageSize = pageSize, PageNumber = pageNumber }).IsValid.Should().BeTrue();
            new GetLocalizationTimelineRequestValidator().Validate(new GetLocalizationTimelineRequest { PageSize = pageSize, PageNumber = pageNumber }).IsValid.Should().BeTrue();
            new GetTimelineByOperationIdRequestValidator().Validate(new GetTimelineByOperationIdRequest { OperationId = "op1", PageSize = pageSize, PageNumber = pageNumber }).IsValid.Should().BeTrue();
        }

        [Theory]
        [InlineData(0, 1, "PageSize", "INVALID_PAGE_SIZE")]
        [InlineData(101, 1, "PageSize", "INVALID_PAGE_SIZE")]
        [InlineData(-1, 1, "PageSize", "INVALID_PAGE_SIZE")]
        [InlineData(10, 0, "PageNumber", "INVALID_PAGE_NUMBER")]
        [InlineData(10, -3, "PageNumber", "INVALID_PAGE_NUMBER")]
        public void C8_paging_outside_the_limits_is_refused_on_every_timeline_endpoint(int pageSize, int pageNumber, string property, string code)
        {
            var results = new[]
            {
                new GetKeyTimelineRequestValidator().Validate(new GetKeyTimelineRequest { PageSize = pageSize, PageNumber = pageNumber }),
                new GetLocalizationTimelineRequestValidator().Validate(new GetLocalizationTimelineRequest { PageSize = pageSize, PageNumber = pageNumber }),
                new GetTimelineByOperationIdRequestValidator().Validate(new GetTimelineByOperationIdRequest { OperationId = "op1", PageSize = pageSize, PageNumber = pageNumber }),
            };

            results.Should().OnlyContain(r => r.Errors.Single().PropertyName == property && r.Errors.Single().ErrorCode == code);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("CreateDate")]
        [InlineData("lastupdatedate")]
        public void H11_allowed_sort_names_are_accepted(string? sort)
        {
            new GetKeyTimelineRequestValidator().Validate(new GetKeyTimelineRequest { SortProperty = sort }).IsValid.Should().BeTrue();
            new GetLocalizationTimelineRequestValidator().Validate(new GetLocalizationTimelineRequest { SortProperty = sort }).IsValid.Should().BeTrue();
        }

        [Theory]
        [InlineData("Foo")]
        [InlineData("UserId")]
        [InlineData("PreviousData.KeyName")]
        public void C9_other_sort_names_are_refused(string sort)
        {
            new GetKeyTimelineRequestValidator().Validate(new GetKeyTimelineRequest { SortProperty = sort })
                .Errors.Single().ErrorCode.Should().Be("INVALID_SORT_PROPERTY");
            new GetLocalizationTimelineRequestValidator().Validate(new GetLocalizationTimelineRequest { SortProperty = sort })
                .Errors.Single().ErrorCode.Should().Be("INVALID_SORT_PROPERTY");
        }

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        public void C11_an_empty_operation_id_is_refused(string? operationId)
        {
            var result = new GetTimelineByOperationIdRequestValidator().Validate(new GetTimelineByOperationIdRequest { OperationId = operationId! });

            result.Errors.Single().PropertyName.Should().Be("OperationId");
            result.Errors.Single().ErrorCode.Should().Be("OPERATION_ID_REQUIRED");
        }

        [Fact]
        public void The_default_requests_are_valid()
        {
            new GetKeyTimelineRequestValidator().Validate(new GetKeyTimelineRequest()).IsValid.Should().BeTrue();
            new GetLocalizationTimelineRequestValidator().Validate(new GetLocalizationTimelineRequest()).IsValid.Should().BeTrue();
        }
    }
}
