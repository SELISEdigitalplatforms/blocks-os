using Azure;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs;
using DomainService.Configuration;
using Blocks.Genesis;
using Azure.Storage.Sas;
using Microsoft.AspNetCore.Http;
using Storage.DomainService.Utilities;
using Storage.DomainService.Entities;
using Storage.DomainService.Enums;
using System.Diagnostics.CodeAnalysis;
using Blocks.Genesis.Entities.Data;

namespace DomainService.Storage
{
    [ExcludeFromCodeCoverage]
    public class AzureBlobStorageService : IStorageService
    {
        /// <summary>Azure container names are lowercase, 3-63 chars; leaves room for the "-quarantine" suffix.</summary>
        private const int MaxTenantSegmentLength = 63 - 11;

        /// <summary>Azure container names are lowercase, 3-63 chars; leaves room for the "-private" suffix.</summary>
        private const int MaxPrivateTenantSegmentLength = 63 - 8;

        /// <summary>Key prefix of every file stored with <see cref="AccessModifier.Private"/> (see <see cref="StorageKeyBuilder"/>).</summary>
        private const string PrivateKeyPrefix = "Private/";

        /// <summary>Lifetime of the server-generated, never-client-visible SAS used to authorize a same-account copy off a private container.</summary>
        private static readonly TimeSpan InternalCopySasExpiry = TimeSpan.FromMinutes(5);

        /// <summary>The tenant's container with anonymous blob read access. Holds `Public/...` keys (and, until they are moved, legacy `Private/...` keys).</summary>
        private readonly BlobContainerClient _containerClient;

        /// <summary>Private container backing every `Private/...` final key. Never created with public access, so a private file is only reachable through a signed URL.</summary>
        private readonly BlobContainerClient _privateContainerClient;

        /// <summary>Private container backing `Public/Quarantine/...`, `Private/Quarantine/...`, and `Verification/...` candidate keys. Never created with public access.</summary>
        private readonly BlobContainerClient _quarantineContainerClient;

        public AzureBlobStorageService(IConfigurationRepository configurationRepository, StorageConfiguration configuration)
        {
            var blobServiceClient = new BlobServiceClient(configuration.ConnectionString);
            var tenantSegment = BlocksContext.GetContext()?.TenantId.ToLower();

            _containerClient = blobServiceClient.GetBlobContainerClient(tenantSegment);
            _containerClient.CreateIfNotExists(PublicAccessType.Blob);

            _privateContainerClient = blobServiceClient.GetBlobContainerClient(GetPrivateContainerName(tenantSegment));
            _privateContainerClient.CreateIfNotExists(PublicAccessType.None);

            _quarantineContainerClient = blobServiceClient.GetBlobContainerClient(GetQuarantineContainerName(tenantSegment));
            _quarantineContainerClient.CreateIfNotExists(PublicAccessType.None);
        }

        /// <summary>
        /// Name of the tenant's private container: the sanitized tenant segment, trimmed so the name stays
        /// within Azure's 63-character limit, plus "-private". The "-private" and "-quarantine" suffixes
        /// keep it distinct from the tenant's other containers.
        /// </summary>
        internal static string GetPrivateContainerName(string? tenantSegment)
        {
            var sanitized = StorageKeySanitizer.SanitizeTenantSegment(tenantSegment);
            var trimmed = sanitized.Length > MaxPrivateTenantSegmentLength ? sanitized[..MaxPrivateTenantSegmentLength] : sanitized;

            return $"{trimmed}-private";
        }

        /// <summary>True for a key stored with <see cref="AccessModifier.Private"/>, i.e. one that must live in the private container.</summary>
        internal static bool IsPrivateKey(string? key) =>
            key is not null && key.StartsWith(PrivateKeyPrefix, StringComparison.Ordinal);

        /// <summary>The container a key is written to: the private container for `Private/...` keys, the tenant's public container otherwise.</summary>
        private BlobContainerClient TargetFor(string key) => IsPrivateKey(key) ? _privateContainerClient : _containerClient;

        /// <summary>
        /// Finds the blob for a read. A `Private/...` key is looked up in the private container first and,
        /// if it is not there yet, in the public container where it was stored before private files got their
        /// own container.
        /// TODO: remove the legacy lookup once every `Private/...` blob has been moved to the private containers.
        /// </summary>
        private async Task<BlobClient?> FindExistingBlobAsync(string? key)
        {
            if (string.IsNullOrEmpty(key))
                return null;

            var target = TargetFor(key).GetBlobClient(key);
            if (await target.ExistsAsync())
                return target;

            if (!IsPrivateKey(key))
                return null;

            var legacy = _containerClient.GetBlobClient(key);
            return await legacy.ExistsAsync() ? legacy : null;
        }

        private static string GetQuarantineContainerName(string? tenantSegment)
        {
            // Sanitized independently of the primary container's own name, which is left exactly as it
            // is today for existing tenants; only this new derived name needs to be a valid Azure
            // container name regardless of what characters happen to be in the tenant id.
            var sanitized = StorageKeySanitizer.SanitizeTenantSegment(tenantSegment);
            var trimmed = sanitized.Length > MaxTenantSegmentLength ? sanitized[..MaxTenantSegmentLength] : sanitized;

            return $"{trimmed}-quarantine";
        }

        public async Task<Stream?> DownloadFileAsync(string fileName, string? projectKey = null, string? itemId = null, string? versionId = null)
        {
            var blobClient = await FindExistingBlobAsync(fileName);

            if (blobClient is not null)
            {
                var response = await blobClient.DownloadAsync();
                return response.Value.Content;
            }
            return null;
        }

        public async Task<SignedDownloadUrl?> GetDownloadUrlAsync(DownloadUrlRequest request)
        {
            var blobClient = await FindExistingBlobAsync(request.FileName);

            if (blobClient is not null)
            {
                var expiresAtUtc = DateTimeOffset.UtcNow.Add(request.ExpiryDuration);
                var sasBuilder = new BlobSasBuilder
                {
                    BlobContainerName = blobClient.BlobContainerName,
                    BlobName = request.FileName,
                    Resource = "b",
                    ExpiresOn = expiresAtUtc
                };

                sasBuilder.SetPermissions(BlobContainerSasPermissions.Read);

                var sasUri = blobClient.GenerateSasUri(sasBuilder).ToString();
                // A `Private/...` key always keeps its SAS, whatever access modifier the request carries.
                var isAnonymousPublicUrl = request.AccessModifier == AccessModifier.Public && !IsPrivateKey(request.FileName);

                return new SignedDownloadUrl
                {
                    Url = isAnonymousPublicUrl ? StripSasQuery(sasUri) : sasUri,
                    // The Public case strips the SAS token entirely and relies on the container's own
                    // anonymous blob access, so this URL has no meaningful expiry of its own.
                    ExpiresAtUtc = isAnonymousPublicUrl ? null : expiresAtUtc.UtcDateTime
                };
            }
            return null;
        }

        private static string StripSasQuery(string sasUri) => sasUri.Substring(0, sasUri.IndexOf('?'));

        public async Task<IEnumerable<string>> ListFilesAsync()
        {
            var files = new List<string>();

            await foreach (var blob in _containerClient.GetBlobsAsync())
            {
                files.Add(blob.Name);
            }
            await foreach (var blob in _privateContainerClient.GetBlobsAsync())
            {
                files.Add(blob.Name);
            }
            return files;
        }

        public async Task<bool> DeleteFileAsync(string fileInfo)
        {
            await TargetFor(fileInfo).GetBlobClient(fileInfo).DeleteIfExistsAsync();

            // TODO: remove once every `Private/...` blob has been moved to the private containers.
            if (IsPrivateKey(fileInfo))
                await _containerClient.GetBlobClient(fileInfo).DeleteIfExistsAsync();

            return true;
        }

        public async Task<BlobDeleteOutcome> TryDeleteFileAsync(string key)
        {
            var outcome = await TryDeleteFromAsync(TargetFor(key), key).ConfigureAwait(false);
            if (!IsPrivateKey(key))
                return outcome;

            // A `Private/...` key may still sit in the public container where it was stored before private files
            // got their own container; delete it there too so a file deleted during the move does not survive.
            // TODO: remove once every `Private/...` blob has been moved to the private containers.
            var legacyOutcome = await TryDeleteFromAsync(_containerClient, key).ConfigureAwait(false);
            return CombineDeleteOutcomes(outcome, legacyOutcome);
        }

        private static async Task<BlobDeleteOutcome> TryDeleteFromAsync(BlobContainerClient container, string key)
        {
            try
            {
                var response = await container.GetBlobClient(key).DeleteIfExistsAsync().ConfigureAwait(false);
                return MapDeleteResult(response.Value);
            }
            catch (Exception exception) when (MapDeleteException(exception).Status != BlobDeleteStatus.Fatal)
            {
                return MapDeleteException(exception);
            }
        }

        /// <summary>
        /// One outcome for a key deleted from both the private and the legacy public container. A skipped
        /// key wins (the copy that could not be deleted must be logged), then Deleted, then NotFound. Fatal
        /// never reaches here: <see cref="TryDeleteFromAsync"/> rethrows instead.
        /// </summary>
        internal static BlobDeleteOutcome CombineDeleteOutcomes(BlobDeleteOutcome primary, BlobDeleteOutcome legacy)
        {
            if (primary.Status == BlobDeleteStatus.Skipped) return primary;
            if (legacy.Status == BlobDeleteStatus.Skipped) return legacy;
            if (primary.Status == BlobDeleteStatus.Deleted || legacy.Status == BlobDeleteStatus.Deleted) return BlobDeleteOutcome.Deleted;
            return BlobDeleteOutcome.NotFound;
        }

        /// <summary>DeleteIfExists answers false when the blob is already gone.</summary>
        public static BlobDeleteOutcome MapDeleteResult(bool deleted) =>
            deleted ? BlobDeleteOutcome.Deleted : BlobDeleteOutcome.NotFound;

        /// <summary>
        /// 404 means the blob is already gone; 400 and 409 reject only this key (for example an invalid blob
        /// name or a lease); every other status (401, 403, 5xx, 0 for network) and every other exception,
        /// including timeouts and cancellation, is fatal.
        /// </summary>
        public static BlobDeleteOutcome MapDeleteException(Exception exception) => exception switch
        {
            RequestFailedException { Status: 404 } => BlobDeleteOutcome.NotFound,
            RequestFailedException { Status: 400 or 409 } failed => BlobDeleteOutcome.Skipped(failed.Status, failed.ErrorCode),
            _ => BlobDeleteOutcome.Fatal,
        };

        public string GeneratePreSignedUploadUrlAsync(string fileName, TimeSpan expiry)
        {
            var container = TargetFor(fileName);
            var blobClient = container.GetBlobClient(fileName);

            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = container.Name,
                BlobName = fileName,
                Resource = "b",
                ExpiresOn = DateTimeOffset.UtcNow.Add(expiry)
            };

            sasBuilder.SetPermissions(BlobSasPermissions.Write);

            return blobClient.GenerateSasUri(sasBuilder).ToString();
        }

        public Task<bool> UploadFileToSftpAsync(string fileName, string projectKey, string itemId, string versionId, IFormFile file)
        {
            throw new NotImplementedException();
        }

        #region Phase1UploadSecurity

        public Dictionary<string, string> GetRequiredUploadHeaders(string? contentType) =>
            new() { ["x-ms-blob-type"] = "BlockBlob" };

        public string GenerateQuarantineUploadUrl(string key, TimeSpan expiry)
        {
            var blobClient = _quarantineContainerClient.GetBlobClient(key);

            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = _quarantineContainerClient.Name,
                BlobName = key,
                Resource = "b",
                ExpiresOn = DateTimeOffset.UtcNow.Add(expiry)
            };

            sasBuilder.SetPermissions(BlobSasPermissions.Write);

            return blobClient.GenerateSasUri(sasBuilder).ToString();
        }

        public async Task<string?> CopyToVerificationCandidateAsync(string quarantineKey, string candidateKey)
        {
            var source = _quarantineContainerClient.GetBlobClient(quarantineKey);

            if (!await source.ExistsAsync())
                return null;

            var destination = _quarantineContainerClient.GetBlobClient(candidateKey);
            await destination.SyncCopyFromUriAsync(GenerateInternalReadSasUri(source));

            return candidateKey;
        }

        public async Task<StorageObjectMetadata?> GetCandidateMetadataAsync(string candidateKey)
        {
            var blobClient = _quarantineContainerClient.GetBlobClient(candidateKey);

            if (!await blobClient.ExistsAsync())
                return null;

            var properties = await blobClient.GetPropertiesAsync();

            return new StorageObjectMetadata
            {
                SizeInBytes = properties.Value.ContentLength,
                ContentType = properties.Value.ContentType,
                // Hex-encoded so it is directly comparable to an S3 ETag and to a client-declared MD5,
                // both of which this codebase treats as hex - Azure's SDK otherwise exposes it as bytes.
                Checksum = properties.Value.ContentHash is { Length: > 0 } hash ? Convert.ToHexString(hash) : null
            };
        }

        public async Task<byte[]> ReadCandidateInitialBytesAsync(string candidateKey, int byteCount)
        {
            var blobClient = _quarantineContainerClient.GetBlobClient(candidateKey);
            var response = await blobClient.DownloadStreamingAsync(new BlobDownloadOptions { Range = new Azure.HttpRange(0, byteCount) });

            using var buffer = new MemoryStream();
            await response.Value.Content.CopyToAsync(buffer);

            return buffer.ToArray();
        }

        public async Task<Stream> OpenCandidateReadStreamAsync(string candidateKey)
        {
            var blobClient = _quarantineContainerClient.GetBlobClient(candidateKey);
            var response = await blobClient.DownloadStreamingAsync();

            return response.Value.Content;
        }

        public async Task PromoteCandidateToFinalAsync(string candidateKey, string finalKey)
        {
            var source = _quarantineContainerClient.GetBlobClient(candidateKey);
            var destination = TargetFor(finalKey).GetBlobClient(finalKey);

            await destination.SyncCopyFromUriAsync(GenerateInternalReadSasUri(source));
        }

        /// <summary>
        /// Short-lived, server-only read SAS authorizing a same-account copy off the private quarantine
        /// container. Never returned to a caller.
        /// </summary>
        private static Uri GenerateInternalReadSasUri(BlobClient source)
        {
            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = source.BlobContainerName,
                BlobName = source.Name,
                Resource = "b",
                ExpiresOn = DateTimeOffset.UtcNow.Add(InternalCopySasExpiry)
            };

            sasBuilder.SetPermissions(BlobSasPermissions.Read);

            return source.GenerateSasUri(sasBuilder);
        }

        #endregion
    }
}
