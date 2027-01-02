using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Captcha.RequestModel;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.Transfer;
using Configuration.DomainService.Captcha.Validators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Configuration.DomainService.Tests.Captcha;

/// <summary>Spec §6.5: the refusal runs before anything is written, the linked secret included; import and copy report it per item (C6, C7).</summary>
public sealed class CaptchaRefusalTests
{
    private readonly Mock<IKeyValueStore> _store = new();
    private readonly Mock<ISecretService> _secrets = new();
    private readonly Mock<ICaptchaApiRuleGuard> _guard = new();

    public CaptchaRefusalTests()
    {
        _store.Setup(s => s.GetByIdAsync<CaptchaConfigResult>("c1", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new KeyValueItem<CaptchaConfigResult>("c1", "captcha",
                new CaptchaConfigResult { IsEnable = true, Provider = "recaptcha", CaptchaKey = "k", SecretId = "s1" },
                [], DateTime.UtcNow, DateTime.UtcNow, "u", "u", "default"));
    }

    private CaptchaConfigService Service(ICaptchaApiRuleGuard? guard)
    {
        var authorization = new Mock<ISecretAuthorizationService>();
        authorization.Setup(a => a.ResolveContext()).Returns(new SecretCallerContext { TenantId = "t", OrganizationId = "default", UserId = "u", Roles = [], IsRoot = false, Impersonated = false });
        return new CaptchaConfigService(_store.Object, _secrets.Object, Mock.Of<ISecretAuditService>(), authorization.Object,
            new CaptchaConfigValidator(), NullLogger<CaptchaConfigService>.Instance, guard);
    }

    private static SaveCaptchaConfigRequest Request(string? secret = null) =>
        new() { Id = "c1", IsEnable = false, Provider = "recaptcha", CaptchaKey = "k", CaptchaGenerator = "g", CaptchaSecret = secret };

    [Fact]
    public async Task A_refused_save_writes_nothing_not_even_the_secret()
    {
        _guard.Setup(g => g.EnsureSaveAllowedAsync(It.IsAny<SaveCaptchaConfigRequest>(), It.IsAny<CaptchaConfigResult?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CaptchaRequiredByApiRulesException(2));

        var act = () => Service(_guard.Object).SaveAsync(Request("new secret"));

        (await act.Should().ThrowAsync<CaptchaRequiredByApiRulesException>()).Which.Count.Should().Be(2);
        _secrets.Verify(s => s.RotateAsync(It.IsAny<string>(), It.IsAny<RotateSecretRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _secrets.Verify(s => s.SetAsync(It.IsAny<SetSecretRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _secrets.Verify(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Verify(s => s.UpdateByIdAsync(It.IsAny<string>(), It.IsAny<CaptchaConfigResult>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_guard_sees_the_request_and_the_saved_configuration()
    {
        CaptchaConfigResult? seen = null;
        _guard.Setup(g => g.EnsureSaveAllowedAsync(It.IsAny<SaveCaptchaConfigRequest>(), It.IsAny<CaptchaConfigResult?>(), It.IsAny<CancellationToken>()))
            .Callback<SaveCaptchaConfigRequest, CaptchaConfigResult?, CancellationToken>((_, existing, _) => seen = existing)
            .Returns(Task.CompletedTask);
        _store.Setup(s => s.UpdateByIdAsync("c1", It.IsAny<CaptchaConfigResult>(), true, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await Service(_guard.Object).SaveAsync(Request());

        seen!.SecretId.Should().Be("s1");
    }

    [Fact]
    public async Task A_refused_delete_keeps_the_configuration_and_its_secret()
    {
        _guard.Setup(g => g.EnsureDeleteAllowedAsync("c1", It.IsAny<CancellationToken>())).ThrowsAsync(new CaptchaRequiredByApiRulesException(1));

        var act = () => Service(_guard.Object).DeleteAsync("c1");

        await act.Should().ThrowAsync<CaptchaRequiredByApiRulesException>();
        _secrets.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Verify(s => s.DeleteByIdAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Deleting_a_configuration_that_does_not_exist_asks_no_guard()
    {
        await Service(_guard.Object).DeleteAsync("missing");

        _guard.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Import_and_copy_report_the_item_as_refused_with_the_code_and_count()
    {
        var captcha = new Mock<ICaptchaConfigService>();
        captcha.Setup(c => c.GetListAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        captcha.Setup(c => c.SaveAsync(It.IsAny<SaveCaptchaConfigRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CaptchaRequiredByApiRulesException(3));
        var item = new JsonObject { ["provider"] = "recaptcha", ["isEnable"] = false, ["captchaKey"] = "k" };

        var v3 = new Mock<Configuration.DomainService.Captcha.V3.ICaptchaV3ConfigService>();
        var create = () => new CaptchaTransferItems(captcha.Object, v3.Object).CreateAsync(item, CancellationToken.None);
        var update = () => new CaptchaTransferItems(captcha.Object, v3.Object).UpdateAsync(new TransferExisting("c1", "recaptcha", item), item, CancellationToken.None);

        foreach (var act in new[] { create, update })
        {
            var refusal = (await act.Should().ThrowAsync<DataTransferException>()).Which;
            refusal.Code.Should().Be("captcha_required_by_api_rules");
            refusal.Status.Should().Be(409);
            refusal.Values!["count"].Should().Be(3L);
        }
    }

    [Fact]
    public void The_refusal_carries_its_code()
    {
        new CaptchaRequiredByApiRulesException().Message.Should().Be(CaptchaRequiredByApiRulesException.Code);
        new CaptchaRequiredByApiRulesException("m").Message.Should().Be("m");
        new CaptchaRequiredByApiRulesException("m", new InvalidOperationException()).InnerException.Should().NotBeNull();
    }
}
