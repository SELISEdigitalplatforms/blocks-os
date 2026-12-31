using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Configuration.DomainService.Mail.RequestModel;
using Configuration.DomainService.Mail.Validators;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.Validators;
using Configuration.DomainService.Shared.Services;
using Configuration.DomainService.Shared.Utilities;
using Configuration.DomainService.Storage.Entities;
using Configuration.DomainService.Storage.RequestModel;
using Configuration.DomainService.Storage.Repositories;
using Configuration.DomainService.Storage.Validators;
using Configuration.DomainService.Storage;
using Configuration.DomainService.Tests.Webhooks;
using StorageSettings = DomainService.Configuration.StorageSettings;
using FluentAssertions;
using Moq;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.Entities.Os;

namespace Configuration.DomainService.Tests.Validators
{
    public class StorageConfigurationValidatorTests
    {
        private readonly Mock<IStorageConfigurationRepository> _repo = new();

        private readonly TableDnsResolver _dns = new()
        {
            Hosts =
            {
                ["sftp.example.com"] = [IPAddress.Parse("93.184.216.34")],
                ["s3.example.com"] = [IPAddress.Parse("93.184.216.34")],
                ["localhost"] = [IPAddress.Loopback, IPAddress.IPv6Loopback],
                ["files.internal.example"] = [IPAddress.Parse("10.1.2.3")],
                ["mixed.example.com"] = [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("192.168.1.5")]
            }
        };

        private StorageConfigurationValidator Validator() => new(_repo.Object, _dns);

        private static SaveStorageConfigurationRequest HostRequest(string strategy, string? host) => new()
        {
            Name = "own-server",
            StorageStrategy = strategy,
            Host = host,
            UserName = "user",
            Password = "pass",
            RemoteBasePath = "/data",
            AccessKey = "access",
            SecretKey = "secret"
        };

        private const string Fingerprint = "SHA256:nThbg6kXUpJWGl7E1IGOCspRomTxdCARLviKw6E5SY8";

        [Theory]
        [InlineData(null, true)]
        [InlineData("", true)]
        [InlineData(Fingerprint, true)]
        [InlineData(Fingerprint + "=", true)]
        [InlineData(Fingerprint + ", " + Fingerprint, true)]
        [InlineData(Fingerprint + ",", false)]
        [InlineData("nThbg6kXUpJWGl7E1IGOCspRomTxdCARLviKw6E5SY8", false)]
        [InlineData("SHA256:short", false)]
        [InlineData("MD5:16:27:ac:a5:76:28:2d:36:63:1b:56:4d:eb:df:a6:48", false)]
        public async Task Validate_HostKeyFingerprint_OnCreateAndUpdate(string? fingerprint, bool valid)
        {
            var create = HostRequest("SftpStorage", "sftp.example.com");
            create.HostKeyFingerprint = fingerprint;
            var update = new SaveStorageConfigurationRequest { UpdateRequest = true, ItemId = "id", HostKeyFingerprint = fingerprint };

            foreach (var request in new[] { create, update })
            {
                var result = await Validator().ValidateAsync(request);
                result.IsValid.Should().Be(valid);
                if (!valid)
                    result.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(StorageConfigurationMessages.HostKeyFingerprintInvalid);
            }
        }

        [Theory]
        [InlineData("SftpStorage", "sftp.example.com")]
        [InlineData("SftpStorage", "93.184.216.34")]
        [InlineData("S3Compatible", "https://s3.example.com")]
        [InlineData("S3Compatible", "http://s3.example.com:9000/")]
        [InlineData("S3Compatible", "s3.example.com:9000")]
        public async Task Validate_Create_PublicHost_IsValid(string strategy, string host)
        {
            var result = await Validator().ValidateAsync(HostRequest(strategy, host));

            result.IsValid.Should().BeTrue();
        }

        [Theory]
        [InlineData("SftpStorage", "127.0.0.1")]
        [InlineData("SftpStorage", "10.255.255.1")]
        [InlineData("SftpStorage", "2130706433")]
        [InlineData("SftpStorage", "127.1")]
        [InlineData("SftpStorage", "localhost")]
        [InlineData("SftpStorage", "files.internal.example")]
        [InlineData("SftpStorage", "mixed.example.com")]
        [InlineData("SftpStorage", "unknown.example.com")]
        [InlineData("S3Compatible", "http://127.0.0.1:5000")]
        [InlineData("S3Compatible", "https://169.254.1.1")]
        [InlineData("S3Compatible", "http://[::1]:9000")]
        [InlineData("S3Compatible", "http://[::ffff:10.0.0.1]")]
        [InlineData("S3Compatible", "192.168.1.5:9000")]
        [InlineData("S3Compatible", "http://user@files.internal.example")]
        [InlineData("S3Compatible", "https://unknown.example.com")]
        [InlineData("S3Compatible", "ftp://s3.example.com")]
        [InlineData("S3Compatible", "https://")]
        public async Task Validate_Create_HostWithoutPublicAddress_FailsOnHost(string strategy, string host)
        {
            var result = await Validator().ValidateAsync(HostRequest(strategy, host));

            result.Errors.Should().ContainSingle().Which.Should().Match<FluentValidation.Results.ValidationFailure>(e =>
                e.PropertyName == nameof(SaveStorageConfigurationRequest.Host) && e.ErrorMessage == StorageConfigurationMessages.HostNotPublic);
        }

        [Theory]
        [InlineData("SftpStorage")]
        [InlineData("S3Compatible")]
        public async Task Validate_Create_EmptyHost_ReportsOneError(string strategy)
        {
            var result = await Validator().ValidateAsync(HostRequest(strategy, ""));

            result.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be("Host must not be empty.");
        }

        /// <summary>Each field is empty in turn, sent as "" and left out. The API answers with one message per field.</summary>
        [Theory]
        [InlineData("SftpStorage", "Name", "Name must not be empty.")]
        [InlineData("SftpStorage", "Host", "Host must not be empty.")]
        [InlineData("SftpStorage", "UserName", "UserName must not be empty.")]
        [InlineData("SftpStorage", "Password", "Password must not be empty.")]
        [InlineData("SftpStorage", "RemoteBasePath", "RemoteBasePath must not be empty.")]
        [InlineData("Azure", "ConnectionString", "ConnectionString must not be empty.")]
        [InlineData("AWS", "AccessKey", "AccessKey must not be empty.")]
        [InlineData("AWS", "SecretKey", "SecretKey must not be empty.")]
        [InlineData("AWS", "CloudStorageRegionEndPoint", "CloudStorageRegionEndPoint must not be empty.")]
        [InlineData("S3Compatible", "Host", "Host must not be empty.")]
        [InlineData("S3Compatible", "AccessKey", "AccessKey must not be empty.")]
        [InlineData("S3Compatible", "SecretKey", "SecretKey must not be empty.")]
        public async Task Validate_Create_AnEmptyField_ReportsOneErrorForThatField(string strategy, string field, string message)
        {
            foreach (var empty in new[] { null, "", " " })
            {
                var request = HostRequest(strategy, strategy == "S3Compatible" ? "https://s3.example.com" : "sftp.example.com");
                request.ConnectionString = "DefaultEndpointsProtocol=https;AccountName=a;AccountKey=a2V5;EndpointSuffix=core.windows.net";
                request.CloudStorageRegionEndPoint = "eu-central-1";
                typeof(SaveStorageConfigurationRequest).GetProperty(field)!.SetValue(request, empty);

                var result = await Validator().ValidateAsync(request);

                var error = result.Errors.Should().ContainSingle().Subject;
                error.PropertyName.Should().Be(field);
                error.ErrorMessage.Should().Be(message);
            }
        }

        [Theory]
        [InlineData("SftpStorage", 5)]
        [InlineData("Azure", 2)]
        [InlineData("AWS", 4)]
        [InlineData("S3Compatible", 4)]
        public async Task Validate_Create_NothingFilledIn_ReportsEveryFieldOnce(string strategy, int fields)
        {
            var result = await Validator().ValidateAsync(new SaveStorageConfigurationRequest { StorageStrategy = strategy });

            result.Errors.Select(e => e.PropertyName).Should().OnlyHaveUniqueItems().And.HaveCount(fields);
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData("", true)]
        [InlineData("1", true)]
        [InlineData("22", true)]
        [InlineData("65535", true)]
        [InlineData("0", false)]
        [InlineData("-22", false)]
        [InlineData("65536", false)]
        [InlineData("70000", false)]
        [InlineData("99999999999", false)]
        [InlineData("22.5", false)]
        [InlineData("2 2", false)]
        [InlineData("ssh", false)]
        public async Task Validate_Sftp_Port(string? port, bool valid)
        {
            var request = HostRequest("SftpStorage", "sftp.example.com");
            request.Port = port;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().Be(valid);
            if (!valid)
                result.Errors.Should().ContainSingle().Which.Should().Match<FluentValidation.Results.ValidationFailure>(e =>
                    e.PropertyName == "Port" && e.ErrorMessage == StorageConfigurationMessages.PortInvalid);
        }

        [Fact]
        public async Task Validate_Update_DoesNotCheckTheHost()
        {
            var request = HostRequest("SftpStorage", "10.1.2.3");
            request.UpdateRequest = true;
            request.ItemId = "existing-id";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_Create_NameAlreadyTaken_FailsOnName()
        {
            // Uniqueness was once bound to ConnectionString, so a taken name passed.
            _repo.Setup(r => r.GetByNameAsync("az"))
                 .ReturnsAsync(new StoredStorageConfiguration(new StorageSettings { Name = "az" }, null));

            var request = new SaveStorageConfigurationRequest
            {
                Name = "az",
                StorageStrategy = "Azure",
                ConnectionString = "DefaultEndpointsProtocol=https;AccountName=acct;AccountKey=abc123==;EndpointSuffix=core.windows.net"
            };

            var result = await Validator().ValidateAsync(request);

            result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.Name));
        }

        [Fact]
        public async Task Validate_Azure_ValidConnectionString_IsValid()
        {
            var request = new SaveStorageConfigurationRequest
            {
                Name = "az",
                StorageStrategy = "Azure",
                ConnectionString = "DefaultEndpointsProtocol=https;AccountName=acct;AccountKey=abc123==;EndpointSuffix=core.windows.net"
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_Azure_InvalidConnectionString_Fails()
        {
            var request = new SaveStorageConfigurationRequest
            {
                Name = "az",
                StorageStrategy = "Azure",
                ConnectionString = "totally-invalid"
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }

        [Fact]
        public async Task Validate_EmptyName_Fails()
        {
            // Provide a valid Azure connection string so only the Name rule fails.
            var request = new SaveStorageConfigurationRequest
            {
                Name = "",
                StorageStrategy = "Azure",
                ConnectionString = "DefaultEndpointsProtocol=https;AccountName=acct;AccountKey=abc123==;EndpointSuffix=core.windows.net"
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.Name));
        }

        [Fact]
        public async Task Validate_UnknownStorageStrategy_Fails()
        {
            var request = new SaveStorageConfigurationRequest { Name = "x", StorageStrategy = "GoogleCloud" };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }

        [Fact]
        public async Task Validate_Sftp_Valid_IsValid()
        {
            var request = new SaveStorageConfigurationRequest
            {
                Name = "sftp",
                StorageStrategy = "SftpStorage",
                Host = "sftp.example.com",
                UserName = "user",
                Password = "pass",
                RemoteBasePath = "/data"
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_Sftp_RelativeRemotePath_Fails()
        {
            var request = new SaveStorageConfigurationRequest
            {
                Name = "sftp",
                StorageStrategy = "SftpStorage",
                Host = "sftp.example.com",
                UserName = "user",
                Password = "pass",
                RemoteBasePath = "/data/../etc"
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.ErrorMessage.Contains("relative segments"));
        }

        [Fact]
        public async Task Validate_Aws_MissingKeys_Fails()
        {
            var request = new SaveStorageConfigurationRequest { Name = "aws", StorageStrategy = "AWS" };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }

        [Fact]
        public async Task Validate_UpdateRequest_WithoutItemId_Fails()
        {
            var request = new SaveStorageConfigurationRequest
            {
                Name = "x",
                StorageStrategy = "Azure",
                ConnectionString = "DefaultEndpointsProtocol=https;AccountName=acct;AccountKey=abc123==;EndpointSuffix=core.windows.net",
                UpdateRequest = true,
                ItemId = ""
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.ItemId));
        }

        [Fact]
        public async Task Validate_UpdateRequest_CarryingOnlyMutableSettings_IsValid()
        {
            // The client sends nothing but the settings an update may change plus the target's id.
            // Requiring a name, a provider or credentials here would reject a perfectly good update,
            // since StorageConfigurationService ignores all of them on an update anyway.
            var request = new SaveStorageConfigurationRequest
            {
                UpdateRequest = true,
                ItemId = "cfg-1",
                UploadUrlExpirySeconds = 900,
                DownloadUrlExpirySeconds = 120,
                MaxFileSizeInBytes = 10_485_760,
                UploadCompletionRequiredFor = new List<string> { "Private" }
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_UpdateRequest_WithMaskedAzureConnectionString_IsValid()
        {
            // A client can only ever echo back the masked connection string the read endpoint gave
            // it ("D****...t"), which can never match the real Azure format rule. Enforcing that rule
            // on an update made every Azure configuration permanently unsaveable.
            var masked = Helper.GetMaskedCloudStorageRegionEndPoint(
                "DefaultEndpointsProtocol=https;AccountName=acct;AccountKey=abc123==;EndpointSuffix=core.windows.net");

            var request = new SaveStorageConfigurationRequest
            {
                Name = "Default",
                StorageStrategy = "Azure",
                ConnectionString = masked,
                UpdateRequest = true,
                ItemId = "cfg-1",
                UploadUrlExpirySeconds = 600,
                DownloadUrlExpirySeconds = 300,
                MaxFileSizeInBytes = 5_242_880
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_UpdateRequest_StillValidatesTheMutableSettings()
        {
            var request = new SaveStorageConfigurationRequest
            {
                UpdateRequest = true,
                ItemId = "cfg-1",
                UploadUrlExpirySeconds = 604_801,
                MaxFileSizeInBytes = 0,
                UploadCompletionRequiredFor = new List<string> { "Secure" }
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.UploadUrlExpirySeconds));
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes));
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.UploadCompletionRequiredFor));
        }

        [Fact]
        public async Task Validate_CreateRequest_StillRequiresNameAndProviderCredentials()
        {
            // The relaxation above must apply to updates only - creating a configuration is still the
            // one request that has to supply a name, a provider and that provider's credentials.
            var request = new SaveStorageConfigurationRequest
            {
                UpdateRequest = false,
                UploadUrlExpirySeconds = 600
            };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.Name));
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.StorageStrategy));
        }

        /// <summary>The configured maximum file size ceiling: 100 x 1024 x 1024 bytes.</summary>
        private const long HundredMbInBytes = 104_857_600;

        private const string HundredMbCeilingMessage = "MaxFileSizeInBytes must be at most 104857600 bytes (100 MB).";

        private static SaveStorageConfigurationRequest UpdateRequestWithMaxFileSize(long maxFileSizeInBytes) => new()
        {
            UpdateRequest = true,
            ItemId = "x",
            MaxFileSizeInBytes = maxFileSizeInBytes
        };

        private static SaveStorageConfigurationRequest ValidAzureRequest() => new()
        {
            Name = "az",
            StorageStrategy = "Azure",
            ConnectionString = "DefaultEndpointsProtocol=https;AccountName=acct;AccountKey=abc123==;EndpointSuffix=core.windows.net"
        };

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(604_801)]
        public async Task Validate_UploadUrlExpirySeconds_OutOfRange_Fails(int value)
        {
            var request = ValidAzureRequest();
            request.UploadUrlExpirySeconds = value;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.UploadUrlExpirySeconds));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(600)]
        [InlineData(604_800)]
        public async Task Validate_UploadUrlExpirySeconds_InRange_IsValid(int value)
        {
            var request = ValidAzureRequest();
            request.UploadUrlExpirySeconds = value;

            var result = await Validator().ValidateAsync(request);

            result.Errors.Should().NotContain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.UploadUrlExpirySeconds));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(604_801)]
        public async Task Validate_DownloadUrlExpirySeconds_OutOfRange_Fails(int value)
        {
            var request = ValidAzureRequest();
            request.DownloadUrlExpirySeconds = value;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.DownloadUrlExpirySeconds));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task Validate_MaxFileSizeInBytes_NotPositive_Fails(long value)
        {
            var request = ValidAzureRequest();
            request.MaxFileSizeInBytes = value;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes));
        }

        [Fact]
        public async Task Validate_MaxFileSizeInBytes_Positive_IsValid()
        {
            var request = ValidAzureRequest();
            request.MaxFileSizeInBytes = 5_242_880;

            var result = await Validator().ValidateAsync(request);

            result.Errors.Should().NotContain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes));
        }

        [Fact]
        public async Task Validate_MaxFileSizeInBytes_Omitted_IsValid()
        {
            // No MaxFileSizeInBytes at all: the configuration keeps the 5 MiB effective default (H8).
            var request = ValidAzureRequest();
            request.MaxFileSizeInBytes.Should().BeNull();

            var result = await Validator().ValidateAsync(request);

            result.Errors.Should().NotContain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes));
        }

        [Fact]
        public async Task Validate_MaxFileSizeInBytes_ExceedsHundredMb_Fails()
        {
            // One byte over the 100 MB ceiling (104,857,600 bytes) is refused on the same key, and the
            // message names the new ceiling (C3, C5).
            var request = ValidAzureRequest();
            request.MaxFileSizeInBytes = HundredMbInBytes + 1;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes))
                .Which.ErrorMessage.Should().Be(HundredMbCeilingMessage);
        }

        [Fact]
        public async Task Validate_MaxFileSizeInBytes_ExactlyHundredMb_IsValid()
        {
            var request = ValidAzureRequest();
            request.MaxFileSizeInBytes = HundredMbInBytes;

            var result = await Validator().ValidateAsync(request);

            result.Errors.Should().NotContain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes));
        }

        [Fact]
        public async Task Validate_MaxFileSizeInBytes_BetweenOldAndNewCeiling_IsValid()
        {
            // 52,428,801 bytes was refused before the ceiling moved to 100 MB (H6).
            var request = ValidAzureRequest();
            request.MaxFileSizeInBytes = 52_428_801;

            var result = await Validator().ValidateAsync(request);

            result.Errors.Should().NotContain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes));
        }

        [Fact]
        public async Task Validate_UpdateRequest_MaxFileSizeInBytes_ExactlyHundredMb_IsValid()
        {
            var request = UpdateRequestWithMaxFileSize(HundredMbInBytes);

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_UpdateRequest_MaxFileSizeInBytes_ExceedsHundredMb_Fails()
        {
            var request = UpdateRequestWithMaxFileSize(HundredMbInBytes + 1);

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.MaxFileSizeInBytes))
                .Which.ErrorMessage.Should().Be(HundredMbCeilingMessage);
        }

        [Theory]
        [MemberData(nameof(AllowedUploadCompletionCombinations))]
        public async Task Validate_UploadCompletionRequiredFor_AllowedCombinations_IsValid(List<string> accessModifiers)
        {
            var request = ValidAzureRequest();
            request.UploadCompletionRequiredFor = accessModifiers;

            var result = await Validator().ValidateAsync(request);

            result.Errors.Should().NotContain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.UploadCompletionRequiredFor));
        }

        public static TheoryData<List<string>> AllowedUploadCompletionCombinations => new()
        {
            new List<string> { "Public" },
            new List<string> { "Private" },
            new List<string> { "Public", "Private" },
        };

        [Fact]
        public async Task Validate_UploadCompletionRequiredFor_DisallowedValue_Fails()
        {
            var request = ValidAzureRequest();
            request.UploadCompletionRequiredFor = new List<string> { "Secure" };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.UploadCompletionRequiredFor));
        }

        [Fact]
        public async Task Validate_UploadCompletionRequiredFor_DuplicateValue_Fails()
        {
            var request = ValidAzureRequest();
            request.UploadCompletionRequiredFor = new List<string> { "Public", "Public" };

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == nameof(SaveStorageConfigurationRequest.UploadCompletionRequiredFor));
        }
    }

    public class MailConfigurationValidatorTests
    {
        private readonly Mock<IConfigurationRepository> _repo = new();

        private MailConfigurationValidator Validator() => new(_repo.Object);

        private static MailConfiguration ValidOutbound() => new()
        {
            ConfigurationName = "Primary",
            ConfigurationId = "cfg-1",
            Host = "smtp.example.com",
            Port = 587,
            SenderName = "Blocks Team",
            SenderAddress = "noreply@example.com",
            SenderUserName = "smtpuser",
            AccountPassword = "password1",
            IsInbound = false
        };

        [Fact]
        public async Task Validate_HappyPathOutbound_IsValid()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);

            var result = await Validator().ValidateAsync(ValidOutbound());

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_DuplicateName_Fails()
        {
            // A different record holds the name, so the edit collides.
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync(new MailServerConfiguration { ItemId = "someone-else", Name = "Primary" });

            var result = await Validator().ValidateAsync(ValidOutbound());

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.ErrorMessage.Contains("unique"));
        }

        [Fact]
        public async Task Validate_InvalidHost_Fails()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);

            var request = ValidOutbound();
            request.Host = "not a host";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task Validate_MissingHost_Fails(string? host)
        {
            // Host is nullable on the request for the platform record only; every other record still needs one.
            var request = ValidOutbound();
            request.Host = host;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.ErrorMessage == "Host is required.");
        }

        [Fact]
        public async Task Validate_OutboundMissingSenderAddress_Fails()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);

            var request = ValidOutbound();
            request.SenderAddress = "";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }

        [Fact]
        public async Task Validate_InboundDoesNotRequireSender_IsValid()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);

            var request = ValidOutbound();
            request.IsInbound = true;
            request.SenderName = null;
            request.SenderAddress = null;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_ShortPassword_Fails()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);

            var request = ValidOutbound();
            request.AccountPassword = "123";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }

        [Fact]
        public async Task Validate_NameHeldByTheRecordBeingEdited_IsValid()
        {
            // Without excluding the current record, every edit that leaves the name alone would
            // collide with itself and nothing could be saved twice.
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync(new MailServerConfiguration { ItemId = "cfg-1", Name = "Primary" });

            var result = await Validator().ValidateAsync(ValidOutbound());

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_CreateWithoutConfigurationId_IsValid()
        {
            // An empty id is how a caller asks for a create; requiring one here rejected every
            // create once the controller stopped minting them.
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);

            var request = ValidOutbound();
            request.ConfigurationId = "";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_OAuthConfiguration_DoesNotRequireUsernameOrPassword()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);

            var request = ValidOutbound();
            request.AuthenticationType = MailAuthenticationType.OAuthClientCredentials;
            request.SenderUserName = "";
            request.AccountPassword = "";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }
    }

    public class NotificationConfigurationValidatorTests
    {
        private readonly Mock<IConfigurationRepository> _repo = new();

        private NotificationConfigurationValidator Validator() => new(_repo.Object);

        private static SaveNotificationConfigurationRequest Valid() => new()
        {
            Name = "notif",
            ChannelToNotify = NotifierTypes.SignalR,
            NotificationType = NotificationReceiverTypes.BroadcastReceiverType,
            EnablePersistence = true,
            NotifyMethod = "push",
            IsUpdateRequest = false
        };

        [Fact]
        public async Task Validate_HappyPath_IsValid()
        {
            _repo.Setup(r => r.GetNotificationConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((NotificationConfiguration?)null);

            var result = await Validator().ValidateAsync(Valid());

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_BuiltInFieldsInRange_IsValid()
        {
            _repo.Setup(r => r.GetNotificationConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((NotificationConfiguration?)null);
            var request = Valid();
            request.IsBuiltIn = true;
            request.IsDisabled = false;
            request.Importance = NotificationImportance.High;
            request.Kind = NotificationKind.Security;
            request.Description = new string('d', 1000);
            request.SourceService = "blocks-iam";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Theory]
        [InlineData("Importance")]
        [InlineData("Kind")]
        [InlineData("Description")]
        [InlineData("SourceService")]
        [InlineData("ConsumerAppRecommendation")]
        [InlineData("ConsumerAppNote")]
        public async Task Validate_BuiltInFieldOutOfRange_Fails(string field)
        {
            _repo.Setup(r => r.GetNotificationConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((NotificationConfiguration?)null);
            var request = Valid();
            switch (field)
            {
                case "Importance": request.Importance = (NotificationImportance)99; break;
                case "Kind": request.Kind = (NotificationKind)99; break;
                case "Description": request.Description = new string('d', 1001); break;
                case "SourceService": request.SourceService = new string('s', 101); break;
                case "ConsumerAppRecommendation": request.ConsumerAppRecommendation = new string('r', 2001); break;
                case "ConsumerAppNote": request.ConsumerAppNote = new string('n', 2001); break;
            }

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.PropertyName == field);
        }

        [Fact]
        public async Task Validate_EmptyName_Fails()
        {
            var request = Valid();
            request.Name = "";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }

        [Fact]
        public async Task Validate_DuplicateName_OnCreate_Fails()
        {
            _repo.Setup(r => r.GetNotificationConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync(new NotificationConfiguration());

            var result = await Validator().ValidateAsync(Valid());

            result.IsValid.Should().BeFalse();
            result.Errors.Should().Contain(e => e.ErrorMessage.Contains("unique"));
        }

        [Fact]
        public async Task Validate_UpdateRequest_SkipsUniquenessCheck()
        {
            _repo.Setup(r => r.GetNotificationConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync(new NotificationConfiguration());

            var request = Valid();
            request.IsUpdateRequest = true;

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeTrue();
        }

        [Fact]
        public async Task Validate_EmptyNotifyMethod_Fails()
        {
            _repo.Setup(r => r.GetNotificationConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((NotificationConfiguration?)null);

            var request = Valid();
            request.NotifyMethod = "";

            var result = await Validator().ValidateAsync(request);

            result.IsValid.Should().BeFalse();
        }
    }
}
