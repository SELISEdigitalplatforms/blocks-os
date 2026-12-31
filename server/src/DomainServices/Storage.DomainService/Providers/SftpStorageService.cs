using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver.Linq;
using Renci.SshNet;
using Storage.DomainService.Entities;
using Storage.DomainService.Utilities;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;
using DomainService.Configuration;

namespace DomainService.Storage.Services
{
    [ExcludeFromCodeCoverage]
    public class SftpStorageService : IStorageService
    {
        private readonly string _sftpHost;
        private readonly string _sftpPort;
        private readonly string _sftpUsername;
        private readonly string _sftpPassword;
        private readonly string _remoteBasePath;
        private readonly string _sftpSecretKey;
        private readonly string? _hostKeyFingerprint;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SftpStorageService> _logger;

        /// <summary>As the 4.2.0 constructor; failures are not logged.</summary>
        public SftpStorageService(IConfiguration configuration, StorageConfiguration storageConfiguration)
            : this(configuration, storageConfiguration, NullLogger<SftpStorageService>.Instance)
        {
        }

        /// <summary>
        /// Failures go to <paramref name="logger"/> with the exception type only: an SSH.NET message can carry the host,
        /// the user or the server's reply. Used by <c>StorageServiceFactory</c> (ActivatorUtilities picks the longest).
        /// </summary>
        [ActivatorUtilitiesConstructor]
        public SftpStorageService(IConfiguration configuration, StorageConfiguration storageConfiguration, ILogger<SftpStorageService> logger)
        {
            _logger = logger ?? NullLogger<SftpStorageService>.Instance;
            _sftpHost = storageConfiguration.Host;
            _sftpPort = storageConfiguration.Port;
            _sftpUsername = storageConfiguration.UserName;
            _sftpPassword = storageConfiguration.Password;
            _remoteBasePath = (storageConfiguration.RemoteBasePath ?? string.Empty).TrimEnd('/');
            _sftpSecretKey = storageConfiguration.SftpSecretKey;
            _hostKeyFingerprint = (storageConfiguration as ResolvedStorageConfiguration)?.HostKeyFingerprint;
            _configuration = configuration;
        }

        /// <summary>22, the SFTP default, when no port is configured.</summary>
        internal static int ParsePort(string? port) => int.TryParse(port, out var parsed) && parsed > 0 ? parsed : 22;

        private SftpClient CreateSftpClient()
        {
            var client = new SftpClient(_sftpHost, ParsePort(_sftpPort), _sftpUsername, _sftpPassword);
            client.HostKeyReceived += (_, key) =>
            {
                // Raised before the login: a server that is not trusted gets neither the password nor a file.
                key.CanTrust = SftpHostKey.IsTrusted(_hostKeyFingerprint, key.FingerPrintSHA256);
                if (!key.CanTrust)
                    _logger.LogError("SFTP connection refused: the server's host key (SHA256:{Fingerprint}) is not one the storage configuration expects", key.FingerPrintSHA256);
            };
            return client;
        }

        /// <summary>
        /// <c>{base}/{projectKey}/{itemId}/{versionId}</c> and the file in it, or null when a part is not one path segment.
        /// An empty project key is a call without a tenant and adds no folder.
        /// </summary>
        private (string Directory, string File)? BuildRemotePath(string fileName, string? projectKey, string? itemId, string? versionId)
        {
            var name = fileName?.TrimStart('/');
            var valid = (string.IsNullOrEmpty(projectKey) || StorageKeySanitizer.IsPathSegment(projectKey))
                && StorageKeySanitizer.IsPathSegment(itemId)
                && StorageKeySanitizer.IsPathSegment(versionId)
                && StorageKeySanitizer.IsPathSegment(name);
            if (!valid)
                return null;

            var directory = $"{_remoteBasePath}/{projectKey}/{itemId}/{versionId}";
            return (directory, $"{directory}/{name}");
        }

        public async Task<bool> UploadFileToSftpAsync(string fileName, string projectKey, string itemId, string versionId, IFormFile file)
        {
            if (BuildRemotePath(fileName, projectKey, itemId, versionId) is not { } remotePath)
            {
                _logger.LogWarning("SFTP upload refused: the file path is not valid");
                return false;
            }

            try
            {
                using var client = CreateSftpClient();
                client.Connect();

                // Ensure the remote directory exists (create if not)
                EnsureRemoteDirectoryExists(client, remotePath.Directory);

                using var fileStream = file.OpenReadStream();

                await Task.Run(() =>
                {
                    client.UploadFile(fileStream, remotePath.File, true);
                });

                client.Disconnect();

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError("SFTP upload failed ({ErrorType})", ex.GetType().Name);
                return false;
            }
        }

        private static void EnsureRemoteDirectoryExists(SftpClient client, string remoteDirectory)
        {
            var parts = remoteDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var currentPathBuilder = new StringBuilder();

            foreach (var part in parts)
            {
                currentPathBuilder.Append('/').Append(part);
                string currentPath = currentPathBuilder.ToString();
                if (!client.Exists(currentPath))
                {
                    client.CreateDirectory(currentPath);
                }
            }
        }

        public async Task<Stream?> DownloadFileAsync(string fileName, string? projectKey = null, string? itemId = null, string? versionId = null)
        {
            if(projectKey == null)
            {
                _logger.LogWarning("SFTP download skipped: no project key");
                return null;
            }

            if (BuildRemotePath(fileName, projectKey, itemId, versionId) is not { } remotePath)
            {
                _logger.LogWarning("SFTP download refused: the file path is not valid");
                return null;
            }

            try
            {
                using var client = CreateSftpClient();
                client.Connect();

                var memoryStream = new MemoryStream();

                await Task.Run(() =>
                {
                    client.DownloadFile(remotePath.File, memoryStream);
                });

                memoryStream.Position = 0; // Reset position so the caller can read

                client.Disconnect();

                return memoryStream;
            }
            catch (Exception ex)
            {
                _logger.LogError("SFTP download failed ({ErrorType})", ex.GetType().Name);
                return null;
            }
        }

        /// <summary>
        /// The folder of one file, from <c>{tenantId}/{itemId}</c> or <c>{itemId}</c>, or of one of its versions, from
        /// <c>{tenantId}/{itemId}/{versionId}</c>; null for any other shape. The item
        /// id is never optional: without it the folder would be the tenant's, and the delete is recursive.
        /// </summary>
        private string? BuildDeleteDirectory(string fileInfo)
        {
            var parts = (fileInfo ?? string.Empty).TrimStart('/').Split('/');
            return parts.Length is 1 or 2 or 3 && parts.All(StorageKeySanitizer.IsPathSegment)
                ? $"{_remoteBasePath}/{string.Join('/', parts)}"
                : null;
        }

        /// <summary>Removes the file's folder after its last version folder.</summary>
        private static void DeleteDirectoryIfEmpty(SftpClient client, string directory)
        {
            if (client.Exists(directory) && client.ListDirectory(directory).All(entry => entry.Name is "." or ".."))
                client.DeleteDirectory(directory);
        }

        public async Task<bool> DeleteFileAsync(string fileInfo)
        {
            var remoteDirectory = BuildDeleteDirectory(fileInfo);
            var isVersionFolder = fileInfo?.TrimStart('/').Count(c => c == '/') == 2;
            if (remoteDirectory == null)
            {
                _logger.LogWarning("SFTP delete skipped: the file path has an unexpected format");
                return false;
            }

            try
            {
                using var client = CreateSftpClient();
                client.Connect();

                await Task.Run(() =>
                {
                    if (client.Exists(remoteDirectory))
                    {
                        DeleteDirectoryRecursive(client, remoteDirectory);
                    }

                    if (isVersionFolder)
                        DeleteDirectoryIfEmpty(client, remoteDirectory[..remoteDirectory.LastIndexOf('/')]);
                });

                client.Disconnect();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError("SFTP delete failed ({ErrorType})", ex.GetType().Name);
                return false;
            }
        }


        /// <summary>
        /// Satisfies the provider contract only: the Local category keeps deleting through <see cref="DeleteFileAsync"/>,
        /// which already reports every failure as false.
        /// </summary>
        public async Task<BlobDeleteOutcome> TryDeleteFileAsync(string key) =>
            await DeleteFileAsync(key).ConfigureAwait(false) ? BlobDeleteOutcome.Deleted : BlobDeleteOutcome.Skipped(0, "sftp");

        private void DeleteDirectoryRecursive(SftpClient client, string directory)
        {
            var filesAndDirs = client.ListDirectory(directory);

            foreach (var entry in filesAndDirs)
            {
                if (entry.Name == "." || entry.Name == "..")
                    continue;

                if (entry.IsDirectory)
                {
                    // Recursive delete for subdirectory
                    DeleteDirectoryRecursive(client, entry.FullName);
                }
                else
                {
                    // Delete file
                    client.DeleteFile(entry.FullName);
                }
            }

            // After contents are cleared, delete the directory itself
            client.DeleteDirectory(directory);
        }

        public async Task<SignedDownloadUrl?> GetDownloadUrlAsync(DownloadUrlRequest request)
        {
            request.RequestUrl = _configuration["DownloadFilesControllerUrl"];
            var expiryUtc = DateTime.UtcNow.Add(request.ExpiryDuration);
            string baseUrl = GetControllerUrl(request.RequestUrl);
            var url = GenerateDownloadUrl(request, baseUrl, expiryUtc);
            return new SignedDownloadUrl { Url = url, ExpiresAtUtc = expiryUtc };
        }

        private string GenerateDownloadUrl(DownloadUrlRequest request, string baseUrl, DateTime expiryUtc)
        {
            SignatureString signatureString = new SignatureString
            {
                ItemId = request.ItemId,
                FileVersion = request.FileVersion,
                ConfiguratioName = request.ConfigurationName,
                AccessModifier = request.AccessModifier.ToString(),
                ProjectKey = request.ProjectKey,
                ExpiryUtc = expiryUtc.ToString("o", CultureInfo.InvariantCulture)
            };

            string raw = JsonSerializer.Serialize(signatureString);

            string signature = DownloadLinkToken.Create(raw, _sftpSecretKey);

            var queryParams = new List<string>
            {
                $"projectkey={Uri.EscapeDataString(request.ProjectKey ?? string.Empty)}",
                $"x-blocks-key={Uri.EscapeDataString(request.ProjectKey ?? string.Empty)}",
                // Read back as DownloadFileRequest.ConfigurationName: it selects the configuration whose key signed the link.
                $"{nameof(DownloadFileRequest.ConfigurationName)}={Uri.EscapeDataString(request.ConfigurationName ?? string.Empty)}",
                $"signature={Uri.EscapeDataString(signature)}"
            };

            // A public file is for anyone with the link: a login page or a mail shows it without a signed-in user.
            var action = request.AccessModifier == AccessModifier.Public ? "public-file" : "downloadfile";
            return $"{baseUrl}/{action}?{string.Join("&", queryParams)}";
        }

        private static string GetControllerUrl(string? fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
                return string.Empty;

            var uri = new Uri(fullPath);
            var segments = uri.AbsolutePath.TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (segments.Length > 1)
            {
                string trimmedPath = $"/{string.Join('/', segments.Take(segments.Length - 1))}";
                return $"{uri.Scheme}://{uri.Host}{(uri.IsDefaultPort ? "" : ":" + uri.Port)}{trimmedPath}";
            }

            return $"{uri.Scheme}://{uri.Host}{(uri.IsDefaultPort ? "" : ":" + uri.Port)}{uri.AbsolutePath}";
        }

        public Task<IEnumerable<string>> ListFilesAsync()
        {
            throw new NotImplementedException();
        }

        public string GeneratePreSignedUploadUrlAsync(string fileName, TimeSpan expiry)
        {
            throw new NotImplementedException();
        }

        // Phase 1 upload completion/verification is scoped to Azure, AWS S3, and S3-compatible
        // providers; SFTP-backed local storage is not a supported target for UploadCompletionRequiredFor.

        public Dictionary<string, string> GetRequiredUploadHeaders(string? contentType) => new();

        public string GenerateQuarantineUploadUrl(string key, TimeSpan expiry) => throw new NotImplementedException();

        public Task<string?> CopyToVerificationCandidateAsync(string quarantineKey, string candidateKey) => throw new NotImplementedException();

        public Task<StorageObjectMetadata?> GetCandidateMetadataAsync(string candidateKey) => throw new NotImplementedException();

        public Task<byte[]> ReadCandidateInitialBytesAsync(string candidateKey, int byteCount) => throw new NotImplementedException();

        public Task<Stream> OpenCandidateReadStreamAsync(string candidateKey) => throw new NotImplementedException();

        public Task PromoteCandidateToFinalAsync(string candidateKey, string finalKey) => throw new NotImplementedException();
    }
}
