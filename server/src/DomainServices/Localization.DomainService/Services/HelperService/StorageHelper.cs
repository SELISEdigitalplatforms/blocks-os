using DomainService.Storage;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Blocks.Genesis.Entities.Data;
using StorageDriver;

namespace Localization.DomainService.Services.HelperService
{
    public class StorageHelper
    {
        public const string PublicAccess = "Public";
        public const string PrivateAccess = "Private";

        /// <summary>The named <see cref="IHttpClientFactory"/> client for the upload PUT.</summary>
        public const string HttpClientName = "LocalizationStorageUpload";

        private readonly ILogger<StorageHelper> _logger;
        private readonly IStorageDriverService _storageDriverService;
        private readonly IHttpClientFactory? _httpClientFactory;

        public StorageHelper(
            ILogger<StorageHelper> logger,
            IStorageDriverService storageDriverService,
            IHttpClientFactory? httpClientFactory = null)
        {
            _logger = logger;
            _storageDriverService = storageDriverService;
            _httpClientFactory = httpClientFactory;
        }

        /// <summary>
        /// Uploads <paramref name="inputStream"/> from its start under <paramref name="fileId"/>: pre-signed URL, PUT, then
        /// completion when Storage asks for it. <paramref name="accessModifier"/> <c>Private</c> makes Storage hand out
        /// signed, expiring download links; <c>Public</c> gives permanent anonymous ones. False when any step fails.
        /// </summary>
        public async Task<bool> SaveIntoStorage(MemoryStream inputStream, string fileId, string fileName, Dictionary<string, object> metaData, string parentDirectoryId, string accessModifier = PublicAccess)
        {
            _logger.LogInformation("SaveIntoStorage: Saving file to storage -- fileId -- {FileId} -- fileName -- {FileName}", fileId, fileName);

            var payload = new GetPreSignedUrlForUploadRequest
            {
                ItemId = fileId,
                MetaData = JsonConvert.SerializeObject(metaData),
                Name = fileName,
                ParentDirectoryId = string.Empty,
                Tags = "[\"File\"]",
                AccessModifier = accessModifier,
                ModuleName = ModuleName.Localization,
            };
            var fileInfo = await _storageDriverService.GetPerSignedUrlForUploadAsync(payload);
            if (fileInfo == null || string.IsNullOrEmpty(fileInfo.UploadUrl))
            {
                _logger.LogError("SaveIntoStorage: Failed to get pre-signed URL for fileId={FileId}", fileId);
                return false;
            }

            // The pre-signed upload URL is a credential, so only the file id is logged.
            _logger.LogInformation("SaveIntoStorage: Uploading fileId={FileId}", fileId);

            // The stream is sent as it is, without another copy.
            inputStream.Position = 0;
            using var request = new HttpRequestMessage(HttpMethod.Put, fileInfo.UploadUrl)
            {
                Content = new StreamContent(inputStream)
            };
            AddAzureBlobHeaders(request);

            HttpClient? ownClient = _httpClientFactory is null ? new HttpClient() : null;
            try
            {
                var httpClient = ownClient ?? _httpClientFactory!.CreateClient(HttpClientName);
                using var httpResponseMessage = await httpClient.SendAsync(request);
                if (!httpResponseMessage.IsSuccessStatusCode)
                {
                    _logger.LogError("SaveIntoStorage: Upload failed with status {StatusCode} for fileId={FileId}", (int)httpResponseMessage.StatusCode, fileId);
                    return false;
                }
            }
            finally
            {
                ownClient?.Dispose();
            }

            if (!fileInfo.UploadCompletionRequired)
            {
                return true;
            }

            var completion = await _storageDriverService.CompleteUploadAsync(new CompleteUploadRequest
            {
                FileId = fileId,
                FileVersionId = fileInfo.FileVersionId,
            });

            if (completion?.VerificationStatus != FileVerificationStatus.Verified)
            {
                _logger.LogError(
                    "SaveIntoStorage: Upload completion rejected fileId={FileId}, reason={RejectionReason}",
                    fileId, completion?.RejectionReason);
                return false;
            }

            return true;
        }

        public void AddAzureBlobHeaders(HttpRequestMessage httpRequestMessage)
        {
            try
            {
                httpRequestMessage.Headers.Add("x-ms-blob-type", "BlockBlob");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
            }
        }
    }
}
