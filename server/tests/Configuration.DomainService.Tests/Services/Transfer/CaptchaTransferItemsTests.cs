using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.Secrets;
using Configuration.DomainService.Captcha.RequestModel;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.Transfer;
using Configuration.DomainService.Captcha.V3;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>CAPTCHA configurations in a migration: no secret out, provider keys, saves through the service, kept secret on update.</summary>
public sealed class CaptchaTransferItemsTests
{
    private readonly Mock<ICaptchaConfigService> _captcha = new();
    private readonly List<SaveCaptchaConfigRequest> _saved = [];

    public CaptchaTransferItemsTests()
    {
        _captcha.Setup(c => c.GetListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new CaptchaConfigResult { Id = "c2", Provider = "hCaptcha", IsEnable = false, CaptchaKey = "site-2", CaptchaGenerator = "gen-2", SecretId = "s2" },
            new CaptchaConfigResult { Id = "c1", Provider = "reCaptcha", IsEnable = true, CaptchaKey = "site-1", CaptchaGenerator = "gen-1", SecretId = "s1" },
        ]);
        _captcha.Setup(c => c.SaveAsync(It.IsAny<SaveCaptchaConfigRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SaveCaptchaConfigRequest, CancellationToken>((r, _) => _saved.Add(r))
            .ReturnsAsync((SaveCaptchaConfigRequest r, CancellationToken _) => new CaptchaConfigResult { Id = r.Id ?? "new-id", Provider = r.Provider });
    }

    private readonly Mock<ICaptchaV3ConfigService> _v3 = new();

    private CaptchaTransferItems Sut() => new(_captcha.Object, _v3.Object);

    [Fact]
    public void The_captcha_secret_is_a_secret_field()
    {
        new CaptchaTransferArea().SecretFields.Should().Equal("captchaSecret");
    }

    [Fact]
    public async Task Export_writes_provider_switch_key_and_generator_in_id_order()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"provider":"reCaptcha","isEnable":true,"captchaKey":"site-1","captchaGenerator":"gen-1"}""",
            """{"provider":"hCaptcha","isEnable":false,"captchaKey":"site-2","captchaGenerator":"gen-2"}""");
    }

    [Fact]
    public async Task Export_of_an_unknown_id_is_item_not_found()
    {
        var act = () => Sut().ExportAsync(["nope"], CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Providers_match_in_any_case()
    {
        var sut = Sut();
        var key = sut.KeyOf(new JsonObject { ["provider"] = " RECAPTCHA " });

        (await sut.FindAsync([key!], CancellationToken.None)).Should().ContainSingle().Which.Id.Should().Be("c1");
    }

    [Fact]
    public async Task Create_saves_a_new_configuration_with_the_given_secret()
    {
        var id = await Sut().CreateAsync(new JsonObject
        {
            ["provider"] = "Turnstile",
            ["isEnable"] = true,
            ["captchaKey"] = "site-3",
            ["captchaGenerator"] = "gen-3",
            ["captchaSecret"] = "typed-secret",
        }, CancellationToken.None);

        id.Should().Be("new-id");
        var saved = _saved.Should().ContainSingle().Subject;
        saved.Id.Should().BeNull();
        saved.Provider.Should().Be("Turnstile");
        saved.IsEnable.Should().BeTrue();
        saved.CaptchaKey.Should().Be("site-3");
        saved.CaptchaGenerator.Should().Be("gen-3");
        saved.CaptchaSecret.Should().Be("typed-secret");
    }

    [Fact]
    public async Task Update_without_a_secret_keeps_the_secret_here()
    {
        var sut = Sut();
        var existing = (await sut.FindAsync(["reCaptcha"], CancellationToken.None))[0];

        await sut.UpdateAsync(existing, new JsonObject { ["provider"] = "reCaptcha", ["isEnable"] = false, ["captchaKey"] = "site-new" }, CancellationToken.None);

        var saved = _saved.Should().ContainSingle().Subject;
        saved.Id.Should().Be("c1");
        saved.IsEnable.Should().BeFalse();
        saved.CaptchaKey.Should().Be("site-new");
        saved.CaptchaSecret.Should().BeNull();
    }

    [Fact]
    public async Task A_refused_save_names_the_provider()
    {
        _captcha.Setup(c => c.SaveAsync(It.IsAny<SaveCaptchaConfigRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SecretValidationException("Provider must not be empty.", "VALIDATION_FAILED"));

        var act = () => Sut().CreateAsync(new JsonObject { ["provider"] = "x" }, CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("provider");
    }
}

/// <summary>The captcha secret read in the source for "Copy secrets".</summary>
public sealed class CaptchaSecretReaderTests
{
    private readonly Mock<ICaptchaConfigService> _captcha = new();
    private readonly Mock<ISecretService> _secrets = new();

    public CaptchaSecretReaderTests()
    {
        _captcha.Setup(c => c.GetListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new CaptchaConfigResult { Id = "c1", Provider = "reCaptcha", SecretId = "s1" },
            new CaptchaConfigResult { Id = "c2", Provider = "hCaptcha", SecretId = "gone" },
            new CaptchaConfigResult { Id = "c3", Provider = "Turnstile" },
        ]);
        _secrets.Setup(s => s.GetValueAsync("s1", It.IsAny<CancellationToken>())).ReturnsAsync("secret-1");
        _secrets.Setup(s => s.GetValueAsync("gone", It.IsAny<CancellationToken>())).ThrowsAsync(new SecretNotFoundException("gone"));
    }

    [Fact]
    public async Task Reads_each_items_secret_by_provider()
    {
        var values = await new CaptchaSecretReader(_captcha.Object, new Mock<ICaptchaV3ConfigService>().Object, _secrets.Object).ReadAsync(
        [
            new JsonObject { ["provider"] = "RECAPTCHA" },
            new JsonObject { ["provider"] = "hCaptcha" },
            new JsonObject { ["provider"] = "Turnstile" },
            new JsonObject { ["provider"] = "Unknown" },
        ], CancellationToken.None);

        values.Should().HaveCount(4);
        values[0].Should().Equal(new Dictionary<string, string> { ["captchaSecret"] = "secret-1" });
        values[1].Should().BeEmpty();
        values[2].Should().BeEmpty();
        values[3].Should().BeEmpty();
    }

    [Fact]
    public void A_new_configuration_needs_no_secret()
    {
        new CaptchaSecretReader(_captcha.Object, new Mock<ICaptchaV3ConfigService>().Object, _secrets.Object).NeedsSecretToCreate(new JsonObject { ["provider"] = "x" }).Should().BeFalse();
    }
}
