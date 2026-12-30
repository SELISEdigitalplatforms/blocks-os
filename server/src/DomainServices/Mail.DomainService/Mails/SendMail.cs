using System.Text.Json.Serialization;
using Blocks.Genesis;

namespace Mail.DomainService.Mails
{
    public class SendMail : BaseMailRequest
    {
        /// <summary>
        /// The organization the mail is sent for: its template is used when it has one for the purpose and language,
        /// otherwise the Default organization's. Optional.
        /// <para>From the <c>blocks_email_listener</c> queue, whose producers are Blocks services, it is used as sent;
        /// a queued mail without it uses the Default organization, and its JSON is unchanged.</para>
        /// <para>Over HTTP it is used only when the caller's token is of the Default organization (or carries none) and
        /// it names an existing, enabled organization of the project. Otherwise it is ignored and the mail is sent for
        /// the token's organization.</para>
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? OrganizationId { get; set; }
    }
}
