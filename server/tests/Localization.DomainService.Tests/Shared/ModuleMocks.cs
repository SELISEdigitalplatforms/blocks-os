using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Moq;

namespace Localization.DomainService.Tests.Shared
{
    /// <summary>
    /// Module setups for key save tests: a new key is saved only into a module that exists (SPEC42 finding 2).
    /// </summary>
    internal static class ModuleMocks
    {
        /// <summary>
        /// Every module id a single save names exists; a bulk save (which reads all modules once) sees
        /// <paramref name="bulkModuleIds"/>. Later setups in a test override this one.
        /// </summary>
        public static void AllExist(Mock<IModuleManagementService> modules, params string[] bulkModuleIds)
        {
            modules.Setup(m => m.GetModulesAsync(It.IsAny<string?>()))
                .ReturnsAsync((string? moduleId) => moduleId == null
                    ? bulkModuleIds.Select(id => new BlocksLanguageModule { ItemId = id, ModuleName = id }).ToList()
                    : new List<BlocksLanguageModule> { new() { ItemId = moduleId, ModuleName = moduleId } });
        }
    }
}
