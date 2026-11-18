using Blocks.Genesis;
using Localization.DomainService.Shared;

namespace Localization.DomainService.Services
{
    public class GetSuggestedGlossariesRequest 
    {
        public string ItemId { get; set; }
        public int MaxResults { get; set; } = 5;
    }
}
