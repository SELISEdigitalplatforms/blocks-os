using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.Genesis;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.Push.Transfer;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Push settings in a transfer file (story #258): one item keyed "push", no key out, key kept on update, refused create names the key.</summary>
public sealed class PushSettingsTransferItemsTests
{
    private readonly Mock<IPushSettingsService> _settings = new();
    private readonly Mock<IPushSettingsRepository> _records = new();
    private readonly List<SavePushSettingsRequest> _saved = [];
    private PushSettingsRecord? _record = new() { Enabled = true, SecretId = "s1", Platforms = new PushPlatformSwitches { Android = true, Ios = false, Web = false } };

    public PushSettingsTransferItemsTests()
    {
        _records.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _record);
        _settings.Setup(s => s.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => PushSettingsView.From(_record));
        _settings.Setup(s => s.SaveAsync(It.IsAny<SavePushSettingsRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SavePushSettingsRequest, CancellationToken>((r, _) => _saved.Add(r))
            .ReturnsAsync(new BaseResponse { IsSuccess = true });
    }

    private PushSettingsTransferItems Sut() => new(_settings.Object, _records.Object);

    [Fact]
    public void The_service_account_key_is_a_secret_field()
    {
        new PushSettingsTransferArea().SecretFields.Should().Equal("serviceAccountJson");
    }

    [Fact]
    public async Task Export_writes_the_switch_and_platforms_only()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Should().ContainSingle().Which.ToJsonString().Should().Be(
            """{"enabled":true,"platforms":{"android":true,"ios":false,"web":false}}""");
    }

    [Fact]
    public async Task No_settings_here_exports_nothing_and_finds_nothing()
    {
        _record = null;

        (await Sut().ExportAsync(null, CancellationToken.None)).Should().BeEmpty();
        (await Sut().FindAsync(["push"], CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task Every_item_has_the_fixed_key_and_matches_the_settings_here()
    {
        var sut = Sut();
        var key = sut.KeyOf([]);

        key.Should().Be("push");
        (await sut.FindAsync([key!], CancellationToken.None)).Should().ContainSingle().Which.Id.Should().Be("push");
    }

    [Fact]
    public async Task Update_without_a_typed_key_keeps_the_key_and_web_config_here()
    {
        var existing = (await Sut().FindAsync(["push"], CancellationToken.None))[0];

        await Sut().UpdateAsync(existing, new JsonObject
        {
            ["enabled"] = false,
            ["platforms"] = new JsonObject { ["android"] = true, ["ios"] = true, ["web"] = false },
        }, CancellationToken.None);

        var saved = _saved.Should().ContainSingle().Subject;
        saved.ServiceAccountJson.Should().BeNull();
        saved.WebConfig.Should().BeNull();
        saved.Enabled.Should().BeFalse();
        saved.Platforms!.Ios.Should().BeTrue();
    }

    [Fact]
    public async Task Create_with_a_typed_key_keeps_push_off_when_the_file_has_it_off()
    {
        _record = null;
        _settings.Setup(s => s.SaveAsync(It.IsAny<SavePushSettingsRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SavePushSettingsRequest, CancellationToken>((r, _) =>
            {
                _saved.Add(r);
                _record = new PushSettingsRecord { Enabled = r.ServiceAccountJson is not null || r.Enabled, SecretId = "s1" };
            })
            .ReturnsAsync(new BaseResponse { IsSuccess = true });

        var id = await Sut().CreateAsync(new JsonObject { ["enabled"] = false, ["serviceAccountJson"] = "{\"type\":\"service_account\"}" }, CancellationToken.None);

        id.Should().Be("push");
        _saved.Should().HaveCount(2);
        _saved[0].ServiceAccountJson.Should().NotBeNull();
        _saved[1].ServiceAccountJson.Should().BeNull();
        _saved[1].Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task A_create_without_a_key_is_refused_naming_the_key()
    {
        _record = null;
        _settings.Setup(s => s.SaveAsync(It.IsAny<SavePushSettingsRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["enabled"] = PushSettingsSavePlan.KeyNeededToEnable } });

        var act = () => Sut().CreateAsync(new JsonObject { ["enabled"] = true }, CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("serviceAccountJson");
    }
}
