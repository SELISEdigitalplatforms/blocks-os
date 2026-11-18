using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    public class TranslateAllRequest 
    {
        public string? ModuleId { get; set; }
        public string MessageCoRelationId { get; set; }
        public string DefaultLanguage { get; set; }
    }
}
