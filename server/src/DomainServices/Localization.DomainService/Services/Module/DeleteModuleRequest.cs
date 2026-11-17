using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    public class DeleteModuleRequest : IProjectKey
    {
        public string ItemId { get; set; }
        public string? TargetModuleId { get; set; }
        public bool DeleteKeys { get; set; }
        public string? ProjectKey { get; set; }
    }
}
