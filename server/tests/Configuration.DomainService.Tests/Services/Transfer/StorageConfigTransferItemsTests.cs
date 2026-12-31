using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;
using Configuration.DomainService.Storage.RequestModel;
using Configuration.DomainService.Storage.Services;
using Configuration.DomainService.Storage.Transfer;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Storage configurations in a transfer file (story #258): no credential out, Default built in, credentials typed per provider, kept on update.</summary>
public sealed class StorageConfigTransferItemsTests
{
    private readonly Mock<IStorageConfigurationService> _storage = new();
    private readonly List<SaveStorageConfigurationRequest> _saved = [];

    public StorageConfigTransferItemsTests()
    {
        _storage.Setup(s => s.GetAllAsync()).ReturnsAsync(
        [
            new StorageConfigurationResponse { ItemId = "d1", Name = "Default", StorageStrategy = "Azure" },
            new StorageConfigurationResponse { ItemId = "s1", Name = "Files", StorageStrategy = "AWS", CloudStorageRegionEndPoint = "eu-west-1", MaxFileSizeInBytes = 1024, UploadCompletionRequiredFor = ["Private"], Host = "" },
        ]);
        _storage.Setup(s => s.SaveAsync(It.IsAny<SaveStorageConfigurationRequest>()))
            .Callback<SaveStorageConfigurationRequest>(_saved.Add)
            .ReturnsAsync((SaveStorageConfigurationRequest r) => new BaseMutationResponse { IsSuccess = true, ItemId = r.ItemId ?? "new-id" });
    }

    private StorageConfigTransferItems Sut() => new(_storage.Object);

    [Fact]
    public void Credentials_are_secret_fields()
    {
        new StorageConfigTransferArea().SecretFields.Should().BeEquivalentTo("connectionString", "secretKey", "accessKey", "password");
    }

    [Fact]
    public async Task Export_leaves_out_default_credentials_and_empty_values()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Should().ContainSingle().Which.ToJsonString().Should().Be(
            """{"name":"Files","storageStrategy":"AWS","cloudStorageRegionEndPoint":"eu-west-1","maxFileSizeInBytes":1024,"uploadCompletionRequiredFor":["Private"]}""");
    }

    [Fact]
    public async Task Default_is_built_in()
    {
        (await Sut().FindAsync(["Default"], CancellationToken.None)).Should().ContainSingle().Which.BuiltIn.Should().BeTrue();
    }

    [Fact]
    public async Task A_new_row_asks_only_for_its_providers_credentials_and_an_update_for_none()
    {
        var files = (await Sut().FindAsync(["Files"], CancellationToken.None))[0];
        var reviews = new List<TransferItemReview>
        {
            Review(0, new JsonObject { ["name"] = "Blob", ["storageStrategy"] = "Azure" }, null),
            Review(1, (JsonObject)files.Item.DeepClone(), files),
            Review(2, new JsonObject { ["name"] = "Files", ["storageStrategy"] = "Azure" }, files),
        };

        await Sut().CheckAsync(reviews, CancellationToken.None);

        reviews[0].Fields.Select(f => f.Field).Should().Equal("connectionString");
        reviews[1].Fields.Should().BeEmpty();
        reviews[1].IsBlocked.Should().BeFalse();
        reviews[2].BlockedCode.Should().Be(DataTransferCodes.UpdateNotAllowed);
    }

    [Fact]
    public async Task Create_sends_everything_with_the_typed_credentials()
    {
        var id = await Sut().CreateAsync(new JsonObject
        {
            ["name"] = "New",
            ["storageStrategy"] = "AWS",
            ["cloudStorageRegionEndPoint"] = "eu-west-1",
            ["accessKey"] = "typed-access",
            ["secretKey"] = "typed-secret",
            ["uploadUrlExpirySeconds"] = 60,
        }, CancellationToken.None);

        id.Should().Be("new-id");
        var saved = _saved.Should().ContainSingle().Subject;
        saved.UpdateRequest.Should().BeFalse();
        saved.Name.Should().Be("New");
        saved.AccessKey.Should().Be("typed-access");
        saved.SecretKey.Should().Be("typed-secret");
        saved.UploadUrlExpirySeconds.Should().Be(60);
    }

    [Fact]
    public async Task Update_sends_only_the_changeable_settings_and_keeps_the_credentials()
    {
        var files = (await Sut().FindAsync(["Files"], CancellationToken.None))[0];

        await Sut().UpdateAsync(files, new JsonObject { ["name"] = "Files", ["storageStrategy"] = "AWS", ["maxFileSizeInBytes"] = 2048 }, CancellationToken.None);

        var saved = _saved.Should().ContainSingle().Subject;
        saved.UpdateRequest.Should().BeTrue();
        saved.ItemId.Should().Be("s1");
        saved.MaxFileSizeInBytes.Should().Be(2048);
        saved.AccessKey.Should().BeNull();
        saved.SecretKey.Should().BeNull();
        saved.StorageStrategy.Should().BeNull();
    }

    [Fact]
    public async Task The_sftp_host_key_fingerprint_is_exported_and_imported_and_kept_when_a_file_has_none()
    {
        const string fingerprint = "SHA256:nThbg6kXUpJWGl7E1IGOCspRomTxdCARLviKw6E5SY8";
        _storage.Setup(s => s.GetAllAsync()).ReturnsAsync(
            [new StorageConfigurationResponse { ItemId = "f1", Name = "Ftp", StorageStrategy = "SftpStorage", HostKeyFingerprint = fingerprint }]);
        var exported = (await Sut().ExportAsync(null, CancellationToken.None)).Single();
        var existing = (await Sut().FindAsync(["Ftp"], CancellationToken.None))[0];

        await Sut().CreateAsync((JsonObject)exported.DeepClone(), CancellationToken.None);
        exported.Remove("hostKeyFingerprint");
        await Sut().UpdateAsync(existing, exported, CancellationToken.None);

        _saved.Select(r => r.HostKeyFingerprint).Should().Equal(fingerprint, null);
    }

    [Fact]
    public async Task A_create_without_credentials_is_refused_naming_the_field()
    {
        _storage.Setup(s => s.SaveAsync(It.IsAny<SaveStorageConfigurationRequest>()))
            .ReturnsAsync(new BaseMutationResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["SecretKey"] = "SecretKey must not be empty." } });

        var act = () => Sut().CreateAsync(new JsonObject { ["name"] = "New", ["storageStrategy"] = "AWS" }, CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("secretKey");
    }

    private static TransferItemReview Review(int index, JsonObject item, TransferExisting? existing)
    {
        var review = new TransferItemReview(index, item, item["name"]!.GetValue<string>(), existing);
        foreach (var field in new StorageConfigTransferArea().SecretFields) review.Fields.Add(new PreviewField { Field = field });
        return review;
    }
}
