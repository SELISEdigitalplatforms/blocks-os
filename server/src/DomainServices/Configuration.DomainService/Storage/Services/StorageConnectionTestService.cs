using System.Net;
using System.Net.Sockets;
using Blocks.Genesis.Entities.Data;
using Configuration.DomainService.Storage.Repositories;
using Configuration.DomainService.Storage.RequestModel;
using Configuration.DomainService.Webhooks;
using DomainService.Configuration;
using DomainService.Storage.Services;
using FluentValidation;

namespace Configuration.DomainService.Storage.Services
{
    /// <summary>Tries the connection of an SFTP configuration before it is saved, or of a saved one. Saves nothing.</summary>
    public interface IStorageConnectionTestService
    {
        /// <summary>
        /// Takes the save request. <c>UpdateRequest=false</c>: tries the address and login in the request.
        /// <c>UpdateRequest=true</c>: tries the saved configuration <c>ItemId</c> with its own address and login; only
        /// <c>HostKeyFingerprint</c> is taken from the request, and null means the saved one.
        /// </summary>
        Task<TestStorageConnectionResponse> TestAsync(SaveStorageConfigurationRequest request, CancellationToken cancellationToken);
    }

    /// <inheritdoc cref="IStorageConnectionTestService"/>
    public sealed class StorageConnectionTestService : IStorageConnectionTestService
    {
        /// <summary>What the connection depends on. The rest of the form may still be incomplete.</summary>
        private static readonly HashSet<string> _connectionFields = new(StringComparer.Ordinal)
        {
            nameof(SaveStorageConfigurationRequest.Host), nameof(SaveStorageConfigurationRequest.Port),
            nameof(SaveStorageConfigurationRequest.UserName), nameof(SaveStorageConfigurationRequest.Password),
            nameof(SaveStorageConfigurationRequest.RemoteBasePath), nameof(SaveStorageConfigurationRequest.HostKeyFingerprint),
            nameof(SaveStorageConfigurationRequest.ItemId),
        };

        private readonly IStorageConfigurationRepository _repository;
        private readonly IStorageConfigurationProvider _configurations;
        private readonly IValidator<SaveStorageConfigurationRequest> _validator;
        private readonly IWebhookAddressGuard _addressGuard;
        private readonly ISftpConnectionTester _tester;

        public StorageConnectionTestService(
            IStorageConfigurationRepository repository,
            IStorageConfigurationProvider configurations,
            IValidator<SaveStorageConfigurationRequest> validator,
            IWebhookAddressGuard addressGuard,
            ISftpConnectionTester tester)
        {
            _repository = repository;
            _configurations = configurations;
            _validator = validator;
            _addressGuard = addressGuard;
            _tester = tester;
        }

        public async Task<TestStorageConnectionResponse> TestAsync(SaveStorageConfigurationRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!request.UpdateRequest && !StorageTypes.IsLocal(request.StorageStrategy))
                return Invalid(nameof(request.StorageStrategy), StorageConfigurationMessages.OnlySftpCanBeTested);

            var validation = await _validator.ValidateAsync(request, cancellationToken);
            var errors = validation.Errors
                .Where(e => _connectionFields.Contains(e.PropertyName))
                .DistinctBy(e => e.PropertyName)
                .ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
            if (errors.Count > 0)
                return new TestStorageConnectionResponse { IsSuccess = false, Errors = errors };

            var expectedHostKey = request.HostKeyFingerprint;
            StorageConfiguration? configuration;
            if (request.UpdateRequest)
            {
                var saved = (await _repository.GetByItemIdAsync(request.ItemId ?? string.Empty))?.Settings;
                if (saved is null)
                    return Invalid(nameof(request.ItemId), StorageConfigurationMessages.NotFound);

                // A platform-managed configuration uses the platform's server and login: not the project's to try.
                if (saved.IsPlatformManaged || !StorageTypes.IsLocal(saved.StorageStrategy))
                    return Invalid(nameof(request.StorageStrategy), StorageConfigurationMessages.OnlySftpCanBeTested);

                configuration = await _configurations.GetByNameAsync(saved.Name, cancellationToken);
                expectedHostKey ??= saved.HostKeyFingerprint;
            }
            else
            {
                configuration = new StorageConfiguration
                {
                    Host = request.Host, Port = request.Port, UserName = request.UserName, Password = request.Password,
                    RemoteBasePath = request.RemoteBasePath,
                };
            }

            if (configuration is null)
                return Invalid(nameof(request.ItemId), StorageConfigurationMessages.NotFound);
            if (string.IsNullOrEmpty(configuration.Password) || string.IsNullOrEmpty(configuration.UserName))
                return Invalid(nameof(request.Password), StorageConfigurationMessages.LoginNotAvailable);

            // Connects to the address that was checked, so that a second lookup cannot lead somewhere else.
            if (await FindAddressAsync(configuration.Host, cancellationToken) is not { } address)
                return Invalid(nameof(request.Host), StorageConfigurationMessages.HostNotPublic);

            var result = await _tester.TestAsync(configuration, address, expectedHostKey, cancellationToken);
            return new TestStorageConnectionResponse
            {
                IsSuccess = result.Status == SftpConnectionTestStatus.Connected,
                Status = StatusOf(result.Status),
                HostKeyFingerprint = result.HostKeyFingerprint,
            };
        }

        private async Task<IPAddress?> FindAddressAsync(string? host, CancellationToken cancellationToken)
        {
            try
            {
                return await _addressGuard.ResolveAllowedAsync(host ?? string.Empty, cancellationToken);
            }
            catch (Exception ex) when (ex is WebhookAddressRejectedException or SocketException or ArgumentException)
            {
                return null;
            }
        }

        private static string StatusOf(SftpConnectionTestStatus status) => status switch
        {
            SftpConnectionTestStatus.Connected => StorageConnectionTestStatus.Connected,
            SftpConnectionTestStatus.HostKeyRefused => StorageConnectionTestStatus.HostKeyRefused,
            SftpConnectionTestStatus.LoginRefused => StorageConnectionTestStatus.LoginRefused,
            SftpConnectionTestStatus.FolderNotWritable => StorageConnectionTestStatus.FolderNotWritable,
            _ => StorageConnectionTestStatus.ServerNotReached,
        };

        private static TestStorageConnectionResponse Invalid(string field, string message) =>
            new() { IsSuccess = false, Errors = new Dictionary<string, string> { [field] = message } };
    }
}
