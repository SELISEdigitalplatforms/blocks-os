using Blocks.DataTransfer.Migration;
using Blocks.Genesis.Entities.Os;

namespace Identifier.DomainService.Migration
{
    public interface IMigrationService
    {
        Task<MigrationOtpGenerationResponse> Migrate(MigrationRequest request);
        Task<MigrationOtpVerificationResponse> VerifyAsync(MigrationVerifyOtpRequest request);

        /// <summary>Counts per chosen feature in the target; nothing is written.</summary>
        Task<MigrationReviewResponse> ReviewAsync(MigrationRequest request, CancellationToken ct);

        /// <summary>The newest migrations by feature of a project group.</summary>
        Task<IReadOnlyList<TransferMigrationRecord>> GetMigrationsAsync(string tenantGroupId, CancellationToken ct);
        Task<bool> NotifyDataMigrationProgress(bool response, string projectKey, string targetedProjectKey);
        Task<bool> NotifyEnvironmentDataMigration(bool response, string projectKey, string targetedProjectKey);
        Task<bool> NotifyServiceDataMigrationProgress(bool response, string projectKey, string targetedProjectKey);
        Task<bool> NotifyDataMigrationEvent(bool response, string projectKey, string targetedProjectKey);
        Task<bool> NotifyMigrationStarted(string projectKey, string targetedProjectKey);
        bool AreAllServicesCompleted(MigrationTracker tracker);
        Task<bool> DataCleanupAsync(DataCleanupRequest request);
    }
}