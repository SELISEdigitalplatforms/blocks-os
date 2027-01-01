using Configuration.DomainService.Storage.Repositories;
using Configuration.DomainService.Storage.RequestModel;
using Configuration.DomainService.Webhooks;
using FluentValidation;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Configuration.DomainService.Storage.Validators
{
    public class StorageConfigurationValidator : AbstractValidator<SaveStorageConfigurationRequest>
    {
        /// <summary>Lower bound for a configured upload/download URL expiry, in seconds.</summary>
        private const int MinExpirySeconds = 1;

        /// <summary>Upper bound for a configured upload/download URL expiry (7 days), so a signed URL cannot be made effectively permanent.</summary>
        private const int MaxExpirySeconds = 604_800;

        /// <summary>Upper bound for a configured maximum file size (100 MB), matching the client form's own limit.</summary>
        private const long MaxFileSizeInBytesLimit = 100 * 1024 * 1024;

        /// <summary>Room for the keys of a server and their replacements.</summary>
        private const int MaxHostKeyFingerprintLength = 1000;

        /// <summary>32 bytes in Base64, without padding.</summary>
        private const int Sha256Base64Length = 43;

        /// <summary>The only access modifiers <c>UploadCompletionRequiredFor</c> may name, matching blocks-data's <c>AccessModifierValidation</c>.</summary>
        private static readonly string[] AllowedUploadCompletionAccessModifiers = { "Public", "Private" };

        private readonly IStorageConfigurationRepository _repository;
        private readonly WebhookAddressGuard _addressGuard;

        /// <summary><paramref name="resolver"/> lets a test answer without DNS; the system's DNS is the default.</summary>
        public StorageConfigurationValidator(IStorageConfigurationRepository repository, IWebhookDnsResolver? resolver = null)
        {
            _repository = repository;
            _addressGuard = new WebhookAddressGuard(resolver ?? new SystemDnsResolver());

            // One error per field: the first rule that fails. The rules after a NotEmpty read the value and need it to be
            // there, and the response has room for one message per field.
            RuleLevelCascadeMode = CascadeMode.Stop;

            // An update only ever changes the Phase 1 upload/verification settings below. The configuration
            // name, the provider identity and its credentials are fixed once a configuration exists -
            // StorageConfigurationService ignores them on an update - so requiring them here would only reject
            // requests whose values are ignored anyway. It would also be impossible to satisfy: the read
            // endpoint never returns a secret, only its status.
            When(config => config.UpdateRequest, () =>
            {
                RuleFor(config => config.ItemId)
                .Cascade(CascadeMode.Stop)
                .NotEmpty()
                .WithMessage("ItemId should not be empty");
            });

            When(config => !config.UpdateRequest, () =>
            {
                //Validate Name
                RuleFor(config => config.Name)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty()
                    .WithMessage("Name must not be empty.")
                    .MustAsync(IsUniqueNameAsync)
                    .WithMessage(StorageConfigurationMessages.NameNotUnique);

                // Validate StorageStrategy
                RuleFor(config => config.StorageStrategy)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty()
                    .WithMessage("StorageStrategy must not be empty.")
                    .Must(strategy => strategy == "Azure" || strategy == "AWS" || strategy == "SftpStorage" || strategy == "S3Compatible")
                    .WithMessage("StorageStrategy must be one of the following values: 'Azure', 'AWS', 'SftpStorage', 'S3Compatible'.");
            });

            // Validate Phase 1 upload-security fields
            RuleFor(config => config.UploadUrlExpirySeconds)
                .InclusiveBetween(MinExpirySeconds, MaxExpirySeconds)
                .WithMessage($"UploadUrlExpirySeconds must be between {MinExpirySeconds} and {MaxExpirySeconds} seconds.")
                .When(config => config.UploadUrlExpirySeconds.HasValue);

            RuleFor(config => config.DownloadUrlExpirySeconds)
                .InclusiveBetween(MinExpirySeconds, MaxExpirySeconds)
                .WithMessage($"DownloadUrlExpirySeconds must be between {MinExpirySeconds} and {MaxExpirySeconds} seconds.")
                .When(config => config.DownloadUrlExpirySeconds.HasValue);

            RuleFor(config => config.MaxFileSizeInBytes)
                .GreaterThan(0)
                .WithMessage("MaxFileSizeInBytes must be a positive value.")
                .LessThanOrEqualTo(MaxFileSizeInBytesLimit)
                .WithMessage($"MaxFileSizeInBytes must be at most {MaxFileSizeInBytesLimit} bytes (100 MB).")
                .When(config => config.MaxFileSizeInBytes.HasValue);

            RuleFor(config => config.UploadCompletionRequiredFor)
                .Must(HaveOnlyAllowedAndUniqueAccessModifiers)
                .WithMessage($"UploadCompletionRequiredFor may only contain unique values from: {string.Join(", ", AllowedUploadCompletionAccessModifiers)}.")
                .When(config => config.UploadCompletionRequiredFor != null);

            // On a create and an update: the server's key can change, the rest of its address cannot.
            RuleFor(config => config.HostKeyFingerprint)
                .Cascade(CascadeMode.Stop)
                .MaximumLength(MaxHostKeyFingerprintLength)
                .WithMessage(StorageConfigurationMessages.HostKeyFingerprintInvalid)
                .Must(HaveOnlySha256Fingerprints)
                .WithMessage(StorageConfigurationMessages.HostKeyFingerprintInvalid)
                .When(config => !string.IsNullOrWhiteSpace(config.HostKeyFingerprint));

            When(config => !config.UpdateRequest && config.StorageStrategy == "SftpStorage", () =>
            {
                RuleFor(config => config.Host)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty().WithMessage("Host must not be empty.")
                    .Matches(@"^([a-zA-Z0-9\-\.]+)$").WithMessage("Host must be a valid hostname or IP.")
                    .MustAsync((host, cancellationToken) => IsPublicHostAsync(host, cancellationToken))
                    .WithMessage(StorageConfigurationMessages.HostNotPublic);

                //Empty Port will result in 22 (sftp) by default inside service.
                RuleFor(config => config.Port)
                    .Must(IsPort)
                    .WithMessage(StorageConfigurationMessages.PortInvalid)
                    .When(config => !string.IsNullOrWhiteSpace(config.Port));

                RuleFor(config => config.UserName)
                    .NotEmpty().WithMessage("UserName must not be empty.")
                    .MinimumLength(3).WithMessage("UserName must be at least 3 characters.");

                RuleFor(config => config.Password)
                    .NotEmpty()
                    .WithMessage("Password must not be empty.");

                RuleFor(config => config.RemoteBasePath)
                    .NotEmpty().WithMessage("RemoteBasePath must not be empty.")
                    .Must(path => path.StartsWith('/')).WithMessage("RemoteBasePath must start with a '/'")
                    .Must(path => !path.Contains("..")).WithMessage("RemoteBasePath must not contain relative segments ('..')");
            });

            When(config => !config.UpdateRequest && config.StorageStrategy == "Azure", () =>
            {
                // Validate ConnectionString
                RuleFor(config => config.ConnectionString)
                    .NotEmpty()
                    .WithMessage("ConnectionString must not be empty.")
                    .Must(IsAzureStorageConnectionStringValid)
                    .WithMessage("ConnectionString format is invalid");
            });

            When(config => !config.UpdateRequest && config.StorageStrategy == "AWS", () =>
            {
                RuleFor(config => config.SecretKey)
                .NotEmpty()
                .WithMessage("SecretKey must not be empty.");

                RuleFor(config => config.AccessKey)
                .NotEmpty()
                .WithMessage("AccessKey must not be empty.");

                RuleFor(config => config.CloudStorageRegionEndPoint)
                .NotEmpty()
                .WithMessage("CloudStorageRegionEndPoint must not be empty.");
            });
            When(config => !config.UpdateRequest && config.StorageStrategy == "S3Compatible", () =>
            {
                RuleFor(config => config.SecretKey)
                .NotEmpty()
                .WithMessage("SecretKey must not be empty.");

                RuleFor(config => config.AccessKey)
                .NotEmpty()
                .WithMessage("AccessKey must not be empty.");

                RuleFor(config => config.Host)
                .Cascade(CascadeMode.Stop)
                .NotEmpty()
                .WithMessage("Host must not be empty.")
                .MustAsync((host, cancellationToken) => IsPublicHostAsync(HostOfUrl(host), cancellationToken))
                .WithMessage(StorageConfigurationMessages.HostNotPublic);
            });
        }

        /// <summary>Digits only: a sign, a decimal point or spaces inside would be read as the default port on a connection.</summary>
        private static bool IsPort(string? value) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= IPEndPoint.MaxPort;

        /// <summary>One or more <c>SHA256:</c> fingerprints (32 bytes in Base64, as ssh-keygen prints them), comma-separated.</summary>
        private static bool HaveOnlySha256Fingerprints(string? value) =>
            (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries).All(IsSha256Fingerprint);

        private static bool IsSha256Fingerprint(string text)
        {
            const string prefix = "SHA256:";
            var encoded = text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..].TrimEnd('=') : string.Empty;
            return encoded.Length == Sha256Base64Length && encoded.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');
        }

        /// <summary>
        /// True when every address of the host is public. A host that cannot be looked up is refused: the address is
        /// only checked here, and it cannot be changed after the configuration is created.
        /// </summary>
        private async Task<bool> IsPublicHostAsync(string? host, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }

            try
            {
                await _addressGuard.ResolveAllowedAsync(host, cancellationToken);
                return true;
            }
            catch (Exception ex) when (ex is WebhookAddressRejectedException or SocketException or ArgumentException)
            {
                return false;
            }
        }

        /// <summary>The host of an S3-compatible endpoint: an http(s) URL, or a bare host with an optional port.</summary>
        private static string? HostOfUrl(string? value)
        {
            var text = value?.Trim() ?? string.Empty;
            if (!text.Contains("://", StringComparison.Ordinal))
            {
                text = "https://" + text;
            }

            return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                ? uri.IdnHost
                : null;
        }

        private static bool HaveOnlyAllowedAndUniqueAccessModifiers(List<string>? accessModifiers)
        {
            if (accessModifiers is null)
            {
                return true;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var accessModifier in accessModifiers)
            {
                if (!AllowedUploadCompletionAccessModifiers.Contains(accessModifier, StringComparer.Ordinal))
                {
                    return false;
                }

                if (!seen.Add(accessModifier))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsAzureStorageConnectionStringValid(string connectionString)
        {
            var pattern = @"^DefaultEndpointsProtocol=(http|https);AccountName=[\w-]+;AccountKey=[\w+=/]+;EndpointSuffix=[\w.]+$";
            return Regex.IsMatch(connectionString, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(500));
        }

        private async Task<bool> IsUniqueNameAsync(string? name, CancellationToken cancellationToken) =>
            await _repository.GetByNameAsync(name ?? string.Empty) is null;
    }
}

