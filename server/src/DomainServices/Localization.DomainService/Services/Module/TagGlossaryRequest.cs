using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    public class TagGlossaryRequest 
    {
        public string ModuleId { get; set; }
        public List<string> GlossaryIds { get; set; } = new();
    }
}
