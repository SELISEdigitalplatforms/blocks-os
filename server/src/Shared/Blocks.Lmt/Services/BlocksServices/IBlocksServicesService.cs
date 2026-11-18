using Blocks.Lmt.Models.BlocksServices;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Blocks.Lmt.Services.BlocksServices
{
    public interface IBlocksServicesService
    {
        Task<List<BlocksServiceItem>> GetBlocksServicesAsync(CancellationToken cancellationToken = default);
    }
}
