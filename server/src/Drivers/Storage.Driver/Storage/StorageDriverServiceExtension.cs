using DomainService.Configuration;
using DomainService.Storage;
using DomainService.Storage.Services;
using DomainService.Storage.Validators;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Storage.Validators;
using StorageDriver;

namespace Blocks.Extension.DependencyInjection
{
    public static class StorageDriverServiceExtension
    {
        public static void RegisterBlocksStorageServices(this IServiceCollection services)
        {
            services.AddSingleton<IStorageDriverService, StorageDriverService>();

            // Register validator
            services.AddTransient<IValidator<GetPreSignedUrlForUploadRequest>, GetPreSignedUrlForUploadRequestValidator>();
            services.AddTransient<IValidator<LocalStorageUploadRequest>, LocalStorageUploadRequestValidator>();

            // Register services
            services.AddTransient<IValidator<UpdateFileRequest>, UpdateFileRequestValidator>();
            services.AddSingleton<IFileManagementService, FileManagementService>();
            services.AddSingleton<IFileRepository, FileRepository>();
            services.AddSingleton<IFileVersionRepository, FileVersionRepository>();
            services.AddSingleton<IFileDirectoryRepository, FileDirectoryRepository>();
            services.AddSingleton<IStorageServiceFactory, StorageServiceFactory>();
            services.AddBlocksStorageConfiguration();
            services.AddSingleton<IObjectAccessRepository, ObjectAccessRepository>();
            services.AddSingleton<IObjectAccessResolver, ObjectAccessResolver>();
            services.AddSingleton<IUploadKeyRouter, UploadKeyRouter>();
            services.AddSingleton<IUploadVerificationService, UploadVerificationService>();

            // In-process default; the Api and workers register a shared (Redis) lock before this call.
            services.TryAddSingleton<IStorageLockProvider, InProcessStorageLockProvider>();

        }
    }
}
