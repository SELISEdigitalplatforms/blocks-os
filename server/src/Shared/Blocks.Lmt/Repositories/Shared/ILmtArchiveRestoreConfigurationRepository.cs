using Blocks.Lmt.Models.Shared;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Blocks.Lmt.Repositories.Shared
{
    public interface ILmtArchiveRestoreConfigurationRepository
    {
        Task<LmtArchiveRestoreConfigurations> GetLmtArchiveRestoreConfigurationsAsync(CancellationToken ct = default);
    }
}
