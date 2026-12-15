using Blocks.Genesis;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails.Recording;
using Mail.DomainService.Utilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Graph.Models;
using System.Net;
using System.Net.Mail;

namespace Mail.DomainService.Mails
{
    public interface INetSmtpClient : IDisposable
    {
        Task SendMailAsync(MailMessage message);
    }

    internal sealed class NetSmtpClientAdapter : INetSmtpClient
    {
        private readonly System.Net.Mail.SmtpClient _client;

        public NetSmtpClientAdapter(System.Net.Mail.SmtpClient client)
        {
            _client = client;
        }

        public Task SendMailAsync(MailMessage message) => _client.SendMailAsync(message);
        public void Dispose() => _client.Dispose();
    }

    public class MicrosoftSmtpClient : ISmtpClient
    {
        private readonly ILogger<MicrosoftSmtpClient> _logger;
        private readonly IConfiguration _configuration;

        public MicrosoftSmtpClient(ILogger<MicrosoftSmtpClient> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;
        }

        protected virtual INetSmtpClient CreateSmtpClient(MailServerConfiguration config)
        {
            var client = new System.Net.Mail.SmtpClient
            {
                Port = config.Port,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                EnableSsl = true,
                Host = config.Host,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(
                    config.SenderUserName,
                    config.AccountPassword),
            };

            return new NetSmtpClientAdapter(client);
        }

        /// <remarks>
        /// An address that cannot be parsed throws out of here (<see cref="FormatException"/>), as it
        /// always has; the orchestrator reports it as <see cref="MailFailureCode.MessageInvalid"/>.
        /// </remarks>
        public async Task<MailSendResult> SendAsync(MailToBeSent mailToBeSent, MailBody mailBody)
        {
            using (var client = CreateSmtpClient(mailToBeSent.MailServerConfiguration))
            {
                using (MailMessage mail = new MailMessage
                {
                    IsBodyHtml = true,
                    Subject = mailBody.Subject,
                    Body = mailBody.Body
                })
                {
                    bool added = AddMessageFrom(mailToBeSent, mail);

                    // Nothing was handed to the server, so this is not an SMTP transport failure.
                    if (!added) return MailSendResult.Failed(MailFailureCode.MessageInvalid);

                    foreach (var s in mailToBeSent.To)
                    {
                        mail.To.Add(new MailAddress(s));
                    }

                    if (mailToBeSent.Cc != null)
                    {
                        foreach (var s in mailToBeSent.Cc)
                        {
                            mail.CC.Add(new MailAddress(s));
                        }
                    }

                    if (mailToBeSent.Bcc != null)
                    {
                        foreach (var s in mailToBeSent.Bcc)
                        {
                            mail.Bcc.Add(new MailAddress(s));
                        }
                    }

                    if (mailToBeSent.ReplyTo != null)
                    {
                        foreach (var reply in mailToBeSent.ReplyTo)
                        {
                            mail.ReplyToList.Add(reply);
                        }
                    }

                    // MailMessage.Dispose() disposes its attachments, and the enclosing using block
                    // owns the message - so these streams must not be wrapped in a using of their own.
                    foreach (var attachment in mailBody.Attachments)
                    {
                        mail.Attachments.Add(new System.Net.Mail.Attachment(
                            new MemoryStream(attachment.Content),
                            attachment.FileName,
                            attachment.ContentType));
                    }

                    try
                    {
                        _logger.LogInformation(
                            "SMTP (System.Net.Mail): sending itemId={ItemId} via {Host}:{Port} with {AttachmentCount} attachment(s)",
                            mailToBeSent.ItemId,
                            mailToBeSent.MailServerConfiguration.Host,
                            mailToBeSent.MailServerConfiguration.Port,
                            mailBody.Attachments.Count);

                        if (mailToBeSent.MailServerConfiguration.SendsSnsHeaders())
                        {
                            // No copy of the body in a header: Exchange Online rejects a header
                            // value over 32,768 characters, so large templates bounced.
                            mail.Headers.Add("X-SES-CONFIGURATION-SET", _configuration["SnsConfigurationName"]);
                            mail.Headers.Add("X-Tenant-Id", BlocksContext.GetContext()?.TenantId);
                            // Links the SES status rows of this mail to its attempt row in the mailbox.
                            mail.Headers.Add(MailAttemptRecorder.MailIdHeader, mailToBeSent.ItemId);
                        }

                        await client.SendMailAsync(mail);
                        return MailSendResult.Success();
                    }
                    catch (Exception e)
                    {
                        _logger.LogError(
                            e,
                            "SMTP (System.Net.Mail) FAILED for itemId={ItemId} host={Host}:{Port}: {ExceptionType}: {Message}",
                            mailToBeSent.ItemId,
                            mailToBeSent.MailServerConfiguration.Host,
                            mailToBeSent.MailServerConfiguration.Port,
                            e.GetType().Name,
                            e.Message);
                        return MailSendResult.Failed(SmtpFailureClassifier.ClassifySystemNet(e), smtpTransport: true);
                    }
                }
            }
        }

        private bool AddMessageFrom(MailToBeSent mailToBeSent, MailMessage message)
        {

            _logger.LogInformation("++Adding message from static configs");

            message.From = new MailAddress(
                address: mailToBeSent.MailServerConfiguration.SenderAddress,
                displayName: mailToBeSent.MailServerConfiguration.SenderName);
            return true;

        }
    }
}
