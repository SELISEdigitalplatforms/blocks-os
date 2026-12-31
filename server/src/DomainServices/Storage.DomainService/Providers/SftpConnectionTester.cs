using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using Blocks.Genesis.Entities.Data;
using DomainService.Configuration;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace DomainService.Storage.Services
{
    /// <summary>What a connection test found: the first step that failed, or <see cref="Connected"/>.</summary>
    public enum SftpConnectionTestStatus
    {
        /// <summary>Logged in, and the base path can be used.</summary>
        Connected = 0,

        /// <summary>No SFTP server answered at the host and port in time.</summary>
        ServerNotReached = 1,

        /// <summary>The server's host key is not one of the expected fingerprints. The login was not sent.</summary>
        HostKeyRefused = 2,

        /// <summary>The server refused the user name or the password.</summary>
        LoginRefused = 3,

        /// <summary>The user cannot create and remove a folder in the base path.</summary>
        FolderNotWritable = 4,
    }

    public sealed class SftpConnectionTestResult(SftpConnectionTestStatus status, string? hostKeyFingerprint)
    {
        public SftpConnectionTestStatus Status { get; } = status;

        /// <summary>The key the server presented (<c>SHA256:...</c>), null when it was not reached.</summary>
        public string? HostKeyFingerprint { get; } = hostKeyFingerprint;
    }

    /// <summary>Tries an SFTP configuration the way an upload uses it, without storing a file.</summary>
    public interface ISftpConnectionTester
    {
        /// <param name="configuration">Port, user name, password and base path.</param>
        /// <param name="address">Where to connect: the configuration's host, already looked up and allowed by the caller.</param>
        /// <param name="expectedHostKeyFingerprint">Comma-separated; empty = any host key is accepted, as for uploads.</param>
        Task<SftpConnectionTestResult> TestAsync(
            StorageConfiguration configuration, IPAddress address, string? expectedHostKeyFingerprint, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ISftpConnectionTester"/>
    [ExcludeFromCodeCoverage]
    public sealed class SftpConnectionTester : ISftpConnectionTester
    {
        /// <summary>For the connection and for each answer of the server: someone is waiting for the result.</summary>
        private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

        public async Task<SftpConnectionTestResult> TestAsync(
            StorageConfiguration configuration, IPAddress address, string? expectedHostKeyFingerprint, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            ArgumentNullException.ThrowIfNull(address);

            var port = SftpStorageService.ParsePort(configuration.Port);
            if (port > IPEndPoint.MaxPort)
                return new SftpConnectionTestResult(SftpConnectionTestStatus.ServerNotReached, null);

            string? fingerprint = null;
            var trusted = true;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(_timeout);

            using var client = new SftpClient(address.ToString(), port, configuration.UserName, configuration.Password);
            client.ConnectionInfo.Timeout = _timeout;
            client.OperationTimeout = _timeout;
            client.HostKeyReceived += (_, key) =>
            {
                fingerprint = "SHA256:" + key.FingerPrintSHA256;
                key.CanTrust = trusted = SftpHostKey.IsTrusted(expectedHostKeyFingerprint, key.FingerPrintSHA256);
            };

            SftpConnectionTestResult Result(SftpConnectionTestStatus status) => new(status, fingerprint);
            try
            {
                await client.ConnectAsync(limit.Token).ConfigureAwait(false);
            }
            catch (SshAuthenticationException)
            {
                return Result(SftpConnectionTestStatus.LoginRefused);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested
                && ex is SshException or SocketException or OperationCanceledException or IOException)
            {
                return Result(trusted ? SftpConnectionTestStatus.ServerNotReached : SftpConnectionTestStatus.HostKeyRefused);
            }

            try
            {
                await Task.Run(() => TryFolder(client, configuration.RemoteBasePath), cancellationToken).ConfigureAwait(false);
                return Result(SftpConnectionTestStatus.Connected);
            }
            catch (Exception ex) when (ex is SshException or SocketException or IOException)
            {
                return Result(SftpConnectionTestStatus.FolderNotWritable);
            }
        }

        /// <summary>
        /// Creates and removes an empty folder in the base path. An upload creates a base path that is not there yet, so
        /// then the nearest folder above it is tried, and nothing is left behind.
        /// </summary>
        private static void TryFolder(SftpClient client, string? basePath)
        {
            var folder = "/" + (basePath ?? string.Empty).Trim('/');
            while (folder.Length > 1 && !client.Exists(folder))
                folder = folder[..Math.Max(1, folder.LastIndexOf('/'))];

            var probe = $"{folder.TrimEnd('/')}/.blocks-connection-test-{Guid.NewGuid():N}";
            client.CreateDirectory(probe);
            client.DeleteDirectory(probe);
        }
    }
}
