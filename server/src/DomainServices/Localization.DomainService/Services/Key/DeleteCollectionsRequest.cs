using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    public class DeleteCollectionsRequest 
    {
        public List<string> Collections { get; set; } = new List<string>();
      
    }
}
