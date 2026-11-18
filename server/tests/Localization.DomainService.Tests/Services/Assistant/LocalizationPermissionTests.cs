using FluentAssertions;
using Localization.DomainService.Utilities;

namespace Localization.DomainService.Tests.Services.Assistant
{
    public class LocalizationPermissionTests
    {
        [Fact]
        public void The_permission_service_is_the_literal_blocks_localization()
        {
            LocalizationConstants.PermissionService.Should().Be("blocks-localization");
        }

        [Theory]
        [InlineData("key::gets", "blocks-localization::key::gets")]
        [InlineData("assistant::getTranslationsuggestion", "blocks-localization::assistant::getTranslationsuggestion")]
        [InlineData("glossary::save", "blocks-localization::glossary::save")]
        public void Permission_strings_start_with_blocks_localization_and_keep_the_old_value(string action, string expected)
        {
            LocalizationConstants.Permission(action).Should().Be(expected);
            LocalizationConstants.Permission(action).Should().StartWith("blocks-localization::");
        }

        [Fact]
        public void The_service_name_constant_is_built_from_the_permission_service()
        {
            Constants.ServiceName.Should().Be(LocalizationConstants.PermissionService);
        }
    }
}
