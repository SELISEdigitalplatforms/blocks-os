using Scheduler.DomainService.Dtos;
using Scheduler.DomainService.Dtos.Responses;
using Blocks.Genesis.Entities.Logic;

namespace Scheduler.DomainService.Repositories
{
    public interface IScheduleRepository
    {
        Task<Schedule?> GetByIdAsync(string scheduleId, string tenantId = "");

        /// <summary>True when the root Tenants registry has the tenant and it is not disabled.</summary>
        Task<bool> IsTenantActiveAsync(string tenantId);
        Task CreateAsync(Schedule schedule);
        Task UpdateAsync(Schedule schedule);
        Task<bool> DeleteAsync(string itemId, string tenantId = "");
        Task<List<SchedularDto>> GetSchedulesFromAllTenantsAsync();
        Task<(List<Schedule>? Items, long TotalCount)> GetAllAsync(string searchKey, int pageNumber, int pageSize, ScheduleKind? scheduleKind = null);

        /// <summary>
        /// The Application schedules the caller may read (all, or those of <paramref name="itemIds"/>), at most
        /// <paramref name="limit"/> + 1: as stored (<see cref="ScheduleExportRead.Stored"/>) and as the caller may view them
        /// (<see cref="ScheduleExportRead.View"/>, same order). Denied reads are empty.
        /// </summary>
        Task<ScheduleExportRead> GetApplicationForExportAsync(IReadOnlyCollection<string>? itemIds, int limit);

        /// <summary>Which of <paramref name="names"/> an Application schedule the caller may read already has.</summary>
        Task<IReadOnlySet<string>> GetApplicationNamesAsync(IReadOnlyCollection<string> names);
    }

    /// <summary>One export read: each schedule as stored and as the caller may view it, in the same order.</summary>
    public sealed record ScheduleExportRead(IReadOnlyList<Schedule> Stored, IReadOnlyList<Schedule> View);
}
