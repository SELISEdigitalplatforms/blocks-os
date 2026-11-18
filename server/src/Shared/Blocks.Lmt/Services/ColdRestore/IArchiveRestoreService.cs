using Blocks.Lmt.Models.ColdRestore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Blocks.Lmt.Services.ColdRestore
{
    public interface IArchiveRestoreService
    {
        Task<StartArchiveRestoreResponse> StartArchiveRestoreAsync(StartArchiveRestoreRequest request, CancellationToken ct = default);
        Task ProcessRestoreAsync(ArchiveRestoreMessage message, CancellationToken ct = default);
        Task CheckPendingHydrationsAsync(CancellationToken ct = default);
        Task DeleteExpiredHydrationJobsAsync(CancellationToken ct = default);
    }
}
