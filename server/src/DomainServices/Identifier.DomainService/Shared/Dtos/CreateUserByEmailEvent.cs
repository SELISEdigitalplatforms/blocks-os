namespace Identifier.DomainService.Dtos
{
    public class CreateUserByEmailEvent
    {
        public string Email { get; set; }
        public string EventQueue { get; set; }
        public string EventType { get; set; }
        public string TenantId { get; set; }

        /// <summary>Send the invitation mail even if the person already has rows for these environments (a deliberate resend).</summary>
        public bool ForceInvitation { get; set; }

        /// <summary>Asks IAM to answer with a <see cref="CreateUserByEmailPostEvent"/> also when it refuses the invitation. An IAM that does not know the field stays silent.</summary>
        public bool ReportFailure { get; set; }

        /// <summary>The user who sent the invitation; IAM hands it back in its answer.</summary>
        public string? RequestedByUserId { get; set; }
    }
}