using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Secrets;
using Configuration.DomainService.Captcha.RequestModel;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.Transfer;
using Configuration.DomainService.Captcha.V3;
using Configuration.DomainService.Shared.Secrets;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>
/// blocks-os#653 §6.7: the reCAPTCHA v3 settings as one more item of the captcha area. No secret in the item, the
/// secret with "Copy secrets", the switch rule (C11, example 6), update, the order, and each failure reason (C5).
/// </summary>
public sealed class CaptchaV3TransferTests
{
    private const string SecretValue = "v3-secret-value";

    private readonly Mock<ICaptchaConfigService> _captcha = new();
    private readonly Mock<ICaptchaV3ConfigService> _v3 = new();
    private readonly List<SaveCaptchaV3ConfigRequest> _saved = [];
    private CaptchaV3ConfigResult? _here;

    public CaptchaV3TransferTests()
    {
        _captcha.Setup(c => c.GetListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new CaptchaConfigResult { Id = "c1", Provider = "reCaptcha", IsEnable = true, CaptchaKey = "site-1", CaptchaGenerator = "gen-1", SecretId = "s1" },
            new CaptchaConfigResult { Id = "c0", Provider = "ReCaptcha-V3", IsEnable = true, CaptchaKey = "old", CaptchaGenerator = "g", SecretId = "s0" },
        ]);
        _v3.Setup(v => v.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _here);
        _v3.Setup(v => v.SaveAsync(It.IsAny<SaveCaptchaV3ConfigRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SaveCaptchaV3ConfigRequest, CancellationToken>((r, _) => _saved.Add(r))
            .ReturnsAsync((SaveCaptchaV3ConfigRequest r, CancellationToken _) => ServiceOutcome<CaptchaV3ConfigResult>.Ok(new CaptchaV3ConfigResult { IsEnable = r.IsEnable }));
    }

    private CaptchaTransferItems Sut() => new(_captcha.Object, _v3.Object);

    private static CaptchaV3ConfigResult Settings(bool isEnable = true, string status = LinkedSecretStatus.Active) => new()
    {
        IsEnable = isEnable,
        CaptchaKey = "site-key",
        Threshold = 0.5,
        SecretId = "v3-secret-id",
        SecretStatus = status,
        IsUsable = true,
        CaptchaRuleCount = 2,
    };

    private static JsonObject Item(bool isEnable = true, double? threshold = 0.5, string? secret = null)
    {
        var item = new JsonObject { ["provider"] = "recaptcha-v3", ["isEnable"] = isEnable, ["captchaKey"] = "site-key" };
        if (threshold is not null) item["threshold"] = threshold;
        if (secret is not null) item["captchaSecret"] = secret;
        return item;
    }

    [Fact]
    public async Task The_export_adds_the_v3_item_after_todays_items_without_its_secret()
    {
        _here = Settings();

        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"provider":"reCaptcha","isEnable":true,"captchaKey":"site-1","captchaGenerator":"gen-1"}""",
            """{"provider":"recaptcha-v3","isEnable":true,"captchaKey":"site-key","threshold":0.5}""");
        items.Last().ToJsonString().Should().NotContain("v3-secret-id").And.NotContain("secret");
    }

    [Fact]
    public async Task Without_v3_settings_the_export_of_todays_items_is_as_before_and_a_record_named_like_v3_is_left_out()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Should().ContainSingle().Which["provider"]!.GetValue<string>().Should().Be("reCaptcha");
    }

    [Fact]
    public async Task The_v3_item_is_found_by_its_reserved_name_in_any_case()
    {
        _here = Settings();
        var sut = Sut();

        var found = await sut.FindAsync([sut.KeyOf(new JsonObject { ["provider"] = " RECAPTCHA-V3 " })!], CancellationToken.None);

        found.Should().ContainSingle().Which.Id.Should().Be(CaptchaTransferItems.V3Id);
    }

    [Fact]
    public void V3_settings_that_are_on_are_written_before_todays_configurations_and_those_that_are_off_after_them()
    {
        var sut = Sut();

        sut.OrderOf(Item(isEnable: true)).Should().BeLessThan(sut.OrderOf(new JsonObject { ["provider"] = "recaptcha" }));
        sut.OrderOf(Item(isEnable: false)).Should().BeGreaterThan(sut.OrderOf(new JsonObject { ["provider"] = "hcaptcha" }));
    }

    [Fact]
    public async Task With_copy_secrets_the_item_brings_site_key_threshold_switch_and_secret()
    {
        var id = await Sut().CreateAsync(Item(secret: SecretValue), CancellationToken.None);

        id.Should().Be(CaptchaTransferItems.V3Id);
        _saved.Should().ContainSingle().Which.Should().BeEquivalentTo(new SaveCaptchaV3ConfigRequest
        {
            IsEnable = true, CaptchaKey = "site-key", Threshold = 0.5, CaptchaSecret = SecretValue,
        });
        _captcha.Verify(c => c.SaveAsync(It.IsAny<SaveCaptchaConfigRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LinkedSecretStatus.Archived)]
    [InlineData(LinkedSecretStatus.Locked)]
    public async Task Settings_that_are_on_without_a_secret_are_saved_off_when_the_target_has_no_active_v3_secret(string? targetStatus)
    {
        _here = targetStatus is null ? null : Settings(isEnable: false, status: targetStatus);

        await Sut().CreateAsync(Item(), CancellationToken.None);

        var saved = _saved.Should().ContainSingle().Subject;
        (saved.IsEnable, saved.CaptchaKey, saved.Threshold, saved.CaptchaSecret).Should().Be((false, "site-key", (double?)0.5, (string?)null));
    }

    [Fact]
    public async Task An_update_without_a_secret_keeps_the_active_secret_here_and_the_switch()
    {
        _here = Settings(isEnable: false);
        var sut = Sut();
        var existing = (await sut.FindAsync(["recaptcha-v3"], CancellationToken.None)).Single();

        await sut.UpdateAsync(existing, Item(threshold: 0.8), CancellationToken.None);

        var saved = _saved.Should().ContainSingle().Subject;
        (saved.IsEnable, saved.Threshold, saved.CaptchaSecret).Should().Be((true, (double?)0.8, (string?)null));
    }

    [Fact]
    public async Task An_item_without_a_threshold_fails_with_threshold_and_the_default_is_not_used()
    {
        var act = () => Sut().CreateAsync(Item(threshold: null), CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        (error.Code, error.Values!["field"]).Should().Be((DataTransferCodes.ValidationFailed, (object?)"threshold"));
        _saved.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CaptchaV3ErrorCodes.ThresholdInvalid, "threshold")]
    [InlineData(CaptchaV3ErrorCodes.SiteKeyRequired, "captchaKey")]
    [InlineData(CaptchaV3ErrorCodes.SecretRequired, "captchaSecret")]
    public async Task A_refused_v3_save_names_its_field(string code, string field)
    {
        _v3.Setup(v => v.SaveAsync(It.IsAny<SaveCaptchaV3ConfigRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceOutcome<CaptchaV3ConfigResult>.BadRequest(code));

        var act = () => Sut().CreateAsync(Item(secret: SecretValue), CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        (error.Code, error.Values!["field"]).Should().Be((DataTransferCodes.ValidationFailed, (object?)field));
    }

    [Fact]
    public async Task Switching_v3_off_while_rules_need_captcha_is_refused_with_the_count()
    {
        _here = Settings();
        _v3.Setup(v => v.SaveAsync(It.IsAny<SaveCaptchaV3ConfigRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CaptchaRequiredByApiRulesException(3));
        var sut = Sut();
        var existing = (await sut.FindAsync(["recaptcha-v3"], CancellationToken.None)).Single();

        var act = () => sut.UpdateAsync(existing, Item(isEnable: false), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        (refusal.Code, refusal.Status, refusal.Values!["count"]).Should().Be(("captcha_required_by_api_rules", 409, (object?)3L));
    }

    [Fact]
    public async Task The_secret_reader_reads_the_v3_secret_for_the_v3_item_only()
    {
        _here = Settings();
        var secrets = new Mock<ISecretService>();
        secrets.Setup(s => s.GetValueAsync("v3-secret-id", It.IsAny<CancellationToken>())).ReturnsAsync(SecretValue);
        secrets.Setup(s => s.GetValueAsync("s1", It.IsAny<CancellationToken>())).ReturnsAsync("v2-secret");

        var values = await new CaptchaSecretReader(_captcha.Object, _v3.Object, secrets.Object).ReadAsync(
            [Item(), new JsonObject { ["provider"] = "reCaptcha" }], CancellationToken.None);

        values[0].Should().Equal(new Dictionary<string, string> { ["captchaSecret"] = SecretValue });
        values[1].Should().Equal(new Dictionary<string, string> { ["captchaSecret"] = "v2-secret" });
        secrets.Verify(s => s.GetValueAsync("s0", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Without_a_v3_item_the_secret_reader_does_not_read_the_v3_settings()
    {
        var secrets = new Mock<ISecretService>();

        await new CaptchaSecretReader(_captcha.Object, _v3.Object, secrets.Object).ReadAsync(
            [new JsonObject { ["provider"] = "reCaptcha" }], CancellationToken.None);

        _v3.Verify(v => v.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void The_existing_item_of_the_v3_settings_uses_the_area_key_kind()
    {
        new TransferExisting(CaptchaTransferItems.V3Id, "recaptcha-v3", Item()).Id.Should().Be("captcha-v3");
    }
}
