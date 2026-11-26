using System.Text.Json.Serialization;
using Blocks.Genesis;

namespace Mail.DomainService.Mails
{
    public class SendMail : BaseMailRequest
    {
        /// <summary>
        /// The organization a queued mail is sent for: its template is used when it has one for the purpose and
        /// language, otherwise the Default organization's. Read only from the <c>blocks_email_listener</c> queue,
        /// whose producers are Blocks services; a send over HTTP ignores it and uses the caller's token organization.
        /// Optional: a queued mail without it uses the Default organization, as before, and its JSON is unchanged.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? OrganizationId { get; set; }
    }
}
