
using Blocks.Genesis;

namespace Identifier.DomainService.Projects
{
    public class RestoreProjectRequest
    {
        public string ItemId { get; set; }
    }

    public class RestoreProjectResponse: BaseResponse
    {
        public string? ItemId { get; set; }
    }
}
