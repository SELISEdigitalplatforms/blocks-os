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
            _configuration = configuration;
        }

        private SftpClient CreateSftpClient()
        {
            int port = int.TryParse(_sftpPort, out var parsedPort) && parsedPort > 0 ? parsedPort : 22;
            return new SftpClient(_sftpHost, port, _sftpUsername, _sftpPassword);
        }

        public async Task<bool> UploadFileToSftpAsync(string fileName, string projectKey, string itemId, string versionId, IFormFile file)
        {
            try
            {
                using var client = CreateSftpClient();
                client.Connect();

                // Prepare remote directory and file path
                string remoteDirectory = $"{_remoteBasePath.TrimEnd('/')}/{projectKey}/{itemId}/{versionId}";
                string remoteFilePath = $"{remoteDirectory}/{fileName.TrimStart('/')}";

                // Ensure the remote directory exists (create if not)
                EnsureRemoteDirectoryExists(client, remoteDirectory);

                using var fileStream = file.OpenReadStream();

                await Task.Run(() =>
                {
                    client.UploadFile(fileStream, remoteFilePath, true);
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

            try
            {
                using var client = CreateSftpClient();
                client.Connect();

                string remoteFilePath = $"{_remoteBasePath.TrimEnd('/')}/{projectKey}/{itemId}/{versionId}/{fileName.TrimStart('/')}";

                var memoryStream = new MemoryStream();

                await Task.Run(() =>
                {
                    client.DownloadFile(remoteFilePath, memoryStream);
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

        public async Task<bool> DeleteFileAsync(string fileInfo)
        {
            try
            {
                using var client = CreateSftpClient();
                client.Connect();

                var parts = fileInfo.Split('/', StringSplitOptions.RemoveEmptyEntries);

                string? remoteDirectory = parts.Length switch
                {
                    2 => $"{_remoteBasePath.TrimEnd('/')}/{parts[0]}/{parts[1]}",
                    1 => $"{_remoteBasePath.TrimEnd('/')}/{parts[0]}",
                    _ => null
                };

                if (remoteDirectory == null)
                {
                    _logger.LogWarning("SFTP delete skipped: the file path has an unexpected format");
                    client.Disconnect();
                    return false;
                }

                await Task.Run(() =>
                {
                    if (client.Exists(remoteDirectory))
                    {
                        DeleteDirectoryRecursive(client, remoteDirectory);
                    }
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

            string signature = AesEncryptionHelper.Encrypt(raw, _sftpSecretKey);

            var queryParams = new List<string>
            {
                $"projectkey={Uri.EscapeDataString(request.ProjectKey ?? string.Empty)}",
                $"x-blocks-key={Uri.EscapeDataString(request.ProjectKey ?? string.Empty)}",
                // Read back as DownloadFileRequest.ConfigurationName: it selects the configuration whose key signed the link.
                $"{nameof(DownloadFileRequest.ConfigurationName)}={Uri.EscapeDataString(request.ConfigurationName ?? string.Empty)}",
                $"signature={Uri.EscapeDataString(signature)}"
            };

            return $"{baseUrl}/downloadfile?{string.Join("&", queryParams)}";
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
