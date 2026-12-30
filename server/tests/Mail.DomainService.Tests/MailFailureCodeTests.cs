using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Mail.DomainService.Mails;
using Mail.DomainService.Mails.Office365;

namespace Mail.DomainService.Tests
{
    /// <summary>
    /// #377 H14, §6.1 and §6.2: the one failure-code catalogue and the send result built from it.
    /// </summary>
    public class MailFailureCodeTests
    {
        private static readonly string[] Catalogue =
        [
            "MAIL_MAPPING_INCOMPLETE", "MAIL_PROVIDER_NOT_REGISTERED", "MAIL_ATTACHMENT_FAILED", "MAIL_CREDENTIAL_FAILED",
            "MAIL_VAULT_UNAVAILABLE", "MAIL_MESSAGE_INVALID", "MAIL_SEND_FAILED", "MAIL_VALIDATION_REJECTED",
            "SMTP_CONNECT_FAILED", "SMTP_TLS_FAILED", "SMTP_AUTHENTICATION_FAILED", "SMTP_RECIPIENT_REJECTED",
            "SMTP_SENDER_REJECTED", "SMTP_THROTTLED", "SMTP_FAILED",
            "O365_CONFIG_INVALID", "O365_SECRET_RESOLUTION_FAILED", "O365_VAULT_UNAVAILABLE", "O365_TOKEN_ACQUISITION_FAILED",
            "O365_TLS_FAILED", "O365_AUTHENTICATION_FAILED", "O365_PERMISSION_DENIED", "O365_MAILBOX_NOT_FOUND",
            "O365_SEND_AS_DENIED", "O365_THROTTLED", "O365_RECIPIENT_REJECTED", "O365_MESSAGE_TOO_LARGE",
            "O365_SMTP_FAILED", "O365_GRAPH_FAILED"
        ];

        private static Dictionary<string, string> Constants(Type type) => type
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

        [Fact]
        public void TheCatalogueHoldsExactlyThe29Codes()
        {
            Constants(typeof(MailFailureCode)).Values.Should().BeEquivalentTo(Catalogue);
        }

        [Fact]
        public void EveryCodeIsUpperCaseLettersDigitsAndUnderscores()
        {
            Constants(typeof(MailFailureCode)).Values.Should().OnlyContain(v => Regex.IsMatch(v, "^[A-Z0-9_]+$"));
        }

        [Fact]
        public void TheOffice365MembersKeepTheirNamesAndTheirValuesAtA9994d8f()
        {
            Constants(typeof(Office365FailureCode)).Should().Equal(new Dictionary<string, string>
            {
                ["ConfigInvalid"] = "O365_CONFIG_INVALID",
                ["SecretResolutionFailed"] = "O365_SECRET_RESOLUTION_FAILED",
                ["VaultUnavailable"] = "O365_VAULT_UNAVAILABLE",
                ["TokenAcquisitionFailed"] = "O365_TOKEN_ACQUISITION_FAILED",
                ["TlsFailed"] = "O365_TLS_FAILED",
                ["AuthenticationFailed"] = "O365_AUTHENTICATION_FAILED",
                ["PermissionDenied"] = "O365_PERMISSION_DENIED",
                ["MailboxNotFound"] = "O365_MAILBOX_NOT_FOUND",
                ["SendAsDenied"] = "O365_SEND_AS_DENIED",
                ["Throttled"] = "O365_THROTTLED",
                ["RecipientRejected"] = "O365_RECIPIENT_REJECTED",
                ["MessageTooLarge"] = "O365_MESSAGE_TOO_LARGE",
                ["SmtpFailed"] = "O365_SMTP_FAILED",
                ["GraphFailed"] = "O365_GRAPH_FAILED"
            });
        }

        [Fact]
        public void ASuccessHasNoCode()
        {
            var result = MailSendResult.Success();

            result.Succeeded.Should().BeTrue();
            result.FailureCode.Should().BeNull();
            result.IsSmtpTransportFailure.Should().BeFalse();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AFailureAlwaysHasItsCode(bool smtpTransport)
        {
            var result = MailSendResult.Failed(MailFailureCode.SmtpFailed, smtpTransport);

            result.Succeeded.Should().BeFalse();
            result.FailureCode.Should().Be(MailFailureCode.SmtpFailed);
            result.IsSmtpTransportFailure.Should().Be(smtpTransport);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public void AFailureWithoutACodeIsRefused(string? code)
        {
            var act = () => MailSendResult.Failed(code!);

            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void AFailureIsNotATransportFailureUnlessSaidSo()
        {
            MailSendResult.Failed(MailFailureCode.SendFailed).IsSmtpTransportFailure.Should().BeFalse();
        }
    }
}
