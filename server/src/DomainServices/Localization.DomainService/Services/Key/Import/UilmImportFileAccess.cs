using StorageDriver;

namespace Localization.DomainService.Services.Import
{
    /// <summary>Where an import reads its stored file from: the file's metadata from storage, its content over HTTP.</summary>
    internal sealed class UilmImportFileAccess
    {
        public UilmImportFileAccess(IStorageDriverService storage, IHttpClientFactory httpClientFactory)
        {
            Storage = storage;
            HttpClientFactory = httpClientFactory;
        }

        public IStorageDriverService Storage { get; }

        public IHttpClientFactory HttpClientFactory { get; }
    }
}
