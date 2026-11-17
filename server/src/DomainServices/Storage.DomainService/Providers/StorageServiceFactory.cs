using DomainService.Storage.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Storage.DomainService.Entities;
using Blocks.Genesis.Entities.Data;

namespace DomainService.Storage
{
    public class StorageServiceFactory : IStorageServiceFactory
    {
        private readonly IServiceProvider _serviceProvider;

        public StorageServiceFactory(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        public IStorageService GetStorageService(StorageConfiguration configuration)
        {
            // The configuration goes straight into the instance it is meant for. It used to be
            // copied into static fields first, which concurrent requests for different tenants
            // shared.
            var provider = configuration.StorageStrategy;

            return provider.ToLower() switch
            {
                "azure" => ActivatorUtilities.CreateInstance<AzureBlobStorageService>(_serviceProvider, configuration),
                "aws" => ActivatorUtilities.CreateInstance<AwsS3StorageService>(_serviceProvider, configuration),
                // The logger is handed over explicitly: the logger constructor is the marked one, and a container
                // without logging (tests, tools) still gets a service that does not log.
                "sftpstorage" => ActivatorUtilities.CreateInstance<SftpStorageService>(
                    _serviceProvider, configuration,
                    _serviceProvider.GetService<ILogger<SftpStorageService>>() ?? NullLogger<SftpStorageService>.Instance),
                "s3compatible" => ActivatorUtilities.CreateInstance<AwsS3CompatibleStorageService>(_serviceProvider, configuration),
                _ => throw new ArgumentException("Invalid storage provider", provider)
            };
        }

    }

    public interface IStorageServiceFactory
    {
        IStorageService GetStorageService(StorageConfiguration configuration);
    }
}
