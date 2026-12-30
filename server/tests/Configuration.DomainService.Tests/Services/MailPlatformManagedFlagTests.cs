using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Mail.Services;
using FluentAssertions;
using Xunit;

namespace Configuration.DomainService.Tests.Services
{
    /// <summary>
    /// The console shows a project's copy of the platform default as managed by the platform. Same rule as the mail
    /// sender's <c>PlatformMailConfigurationSource.IsPlatformCopy</c>: an outbound default with no credential.
    /// </summary>
    public sealed class MailPlatformManagedFlagTests
    {
        [Fact]
        public void An_outbound_default_with_no_credential_is_platform_managed() =>
            MailConfigurationService.IsPlatformCopy(Record()).Should().BeTrue();

        [Fact]
        public void A_default_with_a_password_reference_is_not() =>
            MailConfigurationService.IsPlatformCopy(Record(r => r.AccountPasswordReference = "secret-id")).Should().BeFalse();

        [Fact]
        public void A_default_with_a_plaintext_password_is_not() =>
            MailConfigurationService.IsPlatformCopy(Record(r => r.AccountPassword = "x")).Should().BeFalse();

        [Fact]
        public void A_default_with_an_oauth_client_secret_is_not() =>
            MailConfigurationService.IsPlatformCopy(Record(r => r.ClientSecretReference = "secret-id")).Should().BeFalse();

        [Fact]
        public void A_record_that_is_not_the_default_is_not() =>
            MailConfigurationService.IsPlatformCopy(Record(r => r.IsDefault = false)).Should().BeFalse();

        [Fact]
        public void An_inbound_default_is_not() =>
            MailConfigurationService.IsPlatformCopy(Record(r => r.IsInbound = true)).Should().BeFalse();

        private static MailServerConfiguration Record(System.Action<MailServerConfiguration>? change = null)
        {
            var record = new MailServerConfiguration
            {
                ItemId = "ee01ceae-6332-4e83-b5f3-92a5abd9b326",
                Name = "Default",
                IsDefault = true,
                IsInbound = false,
                SenderName = "Blocks",
                SenderAddress = "noreply@example.com",
            };
            change?.Invoke(record);
            return record;
        }
    }
}
