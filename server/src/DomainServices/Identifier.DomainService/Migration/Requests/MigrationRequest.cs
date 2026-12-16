using Blocks.DataTransfer.Migration;
using Blocks.Genesis;

namespace Identifier.DomainService.Migration
{
    public class MigrationRequest
    {
        public required string ProjectKey { get; set; }
        public required string TargetedProjectKey { get; set; }
        public required string TenantGroupId { get; set; }
        /// <summary>The features to migrate, each with its group's "update existing" and "copy secrets" switches.</summary>
        public List<TransferMigrationChoice> Areas { get; set; } = [];
    }
    public class MigrationReviewResponse : BaseResponse
    {
        public IReadOnlyList<TransferMigrationReview> Areas { get; set; } = [];
    }

    public class MigrationOtpGenerationResponse : BaseResponse
    {
        public string? VerificationId { get; set; }
    }
    public class MigrationOtpData
    {
        public string Code { get; set; } = string.Empty;
        public MigrationRequest Request { get; set; } = null!;

        /// <summary>
        /// Who started this migration. Verify asserts against it, so a verification id alone is
        /// not enough to finish somebody else's migration.
        /// </summary>
        public string IssuedToUserId { get; set; } = string.Empty;
    }

    public enum MigrationServiceNames
    {
        Authentication,
        IAM,
        MFA,
        CAPTCHA,
        Email,
        DataGateway,
        Notifications,
        Storage,
        Language
    }
}
