using Blocks.Genesis;
using Configuration.DomainService.Storage.RequestModel;
using Configuration.DomainService.Storage.Services;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os
{
    [ApiController]
    [Route("[controller]/[action]")]

    public class StorageController : ControllerBase
    {
        private readonly IStorageConfigurationService _storageConfigurationService;
        private readonly IStorageConnectionTestService _connectionTestService;

        public StorageController(IStorageConfigurationService storageConfigurationService, IStorageConnectionTestService connectionTestService)
        {
            _storageConfigurationService = storageConfigurationService;
            _connectionTestService = connectionTestService;
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::storage::mutate")]
        public async Task<BaseMutationResponse> Save([FromBody] SaveStorageConfigurationRequest request)
        {
            return await _storageConfigurationService.SaveAsync(request);
        }

        /// <summary>
        /// Tries the connection of an SFTP configuration and saves nothing. Takes the body of <see cref="Save"/>: with
        /// <c>updateRequest</c> the saved configuration <c>itemId</c> is tried with its own address and login.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::storage::mutate")]
        public async Task<TestStorageConnectionResponse> TestConnection([FromBody] SaveStorageConfigurationRequest request, CancellationToken cancellationToken)
        {
            return await _connectionTestService.TestAsync(request, cancellationToken);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::storage::gets")]
        public async Task<List<StorageConfigurationResponse>> Gets([FromQuery] GetStorageConfigurationsRequest request)
        {
            return await _storageConfigurationService.GetAllAsync();
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::storage::gets")]
        public async Task<StorageConfigurationResponse?> Get([FromQuery] GetStorageConfigurationRequest request)
        {
            return await _storageConfigurationService.GetAsync(request?.ConfigurationName ?? string.Empty);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::storage::mutate")]
        public async Task<BaseResponse> Delete([FromQuery] DeleteStorageConfigurationRequest request)
        {
            return await _storageConfigurationService.DeleteAsync(request?.ConfigurationName ?? string.Empty);
        }

    }
}
