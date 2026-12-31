using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using FluentAssertions;
using Identifier.DomainService.Access.Transfer;
using Moq;

namespace Identifier.DomainService.Tests.Access;

/// <summary>A project's MFA settings in a transfer file: one item, roles by slug, the mail template by name.</summary>
public sealed class MfaTransferItemsTests
{
    private readonly Mock<IIamSettingsTransferClient> _iam = new();
    private readonly Mock<IIamTransferClient> _roles = new();
    private readonly Mock<IMfaMailTemplates> _templates = new();
    private readonly List<JsonObject> _saved = [];

    public MfaTransferItemsTests()
    {
        _iam.Setup(i => i.GetMfaConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => JsonNode.Parse(
            """
            {"enabled":true,"allowedMethods":[2],"requireMfaForAllUsers":false,"mfaRequiredRoles":["manager","admin"],
             "mfaExemptRoles":[],"allowUserOptOut":true,"allowBackupCodes":false,"backupCodesCount":8,
             "mfaTemplate":{"templateName":"old name","templateId":"t1"}}
            """)!.AsObject());
        _iam.Setup(i => i.SaveMfaConfigAsync(It.IsAny<JsonObject>(), It.IsAny<CancellationToken>()))
            .Callback<JsonObject, CancellationToken>((body, _) => _saved.Add(body))
            .ReturnsAsync(new IamTransferResult(true));
        _roles.Setup(r => r.GetRolesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new IamTransferRole("r1", "Admin", "admin", null, CreatedFromDefault: true, "default"),
            new IamTransferRole("r2", "Manager", "manager", null, CreatedFromDefault: false, "default"),
        ]);
        _templates.Setup(t => t.NameAsync("t1", It.IsAny<CancellationToken>())).ReturnsAsync("MFA code");
        _templates.Setup(t => t.IdAsync("MFA code", It.IsAny<CancellationToken>())).ReturnsAsync("t9");
    }

    private MfaTransferItems Sut() => new(_iam.Object, _roles.Object, _templates.Object);

    private static JsonObject Item(string roles = """["admin"]""", string? template = "MFA code") => JsonNode.Parse(
        $$"""
        {"kind":"mfa-config","enabled":true,"allowedMethods":[1,2],"requireMfaForAllUsers":true,"mfaRequiredRoles":{{roles}},
         "mfaExemptRoles":[],"allowUserOptOut":false,"allowBackupCodes":true,"backupCodesCount":10{{(template is null ? "" : $",\"mfaTemplate\":\"{template}\"")}}}
        """)!.AsObject();

    [Fact]
    public async Task Export_writes_one_item_with_sorted_role_slugs_and_the_template_by_its_name_here()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"kind":"mfa-config","enabled":true,"allowedMethods":[2],"requireMfaForAllUsers":false,"mfaRequiredRoles":["admin","manager"],"mfaExemptRoles":[],"allowUserOptOut":true,"allowBackupCodes":false,"backupCodesCount":8,"mfaTemplate":"MFA code"}""");
    }

    [Fact]
    public async Task The_item_has_a_fixed_key_and_is_always_here()
    {
        var sut = Sut();

        sut.KeyOf(Item()).Should().Be(MfaTransferItems.Key);
        sut.KeyOf(new JsonObject { ["kind"] = "other" }).Should().BeNull();
        (await sut.FindAsync([MfaTransferItems.Key], CancellationToken.None)).Should().ContainSingle().Which.Id.Should().Be(MfaTransferItems.Key);
    }

    [Fact]
    public async Task A_role_or_mail_template_not_here_blocks_the_item()
    {
        var roleMissing = new TransferItemReview(0, Item("""["admin","auditor"]"""), MfaTransferItems.Key, null);
        var templateMissing = new TransferItemReview(0, Item(template: "Gone"), MfaTransferItems.Key, null);
        var fine = new TransferItemReview(0, Item(), MfaTransferItems.Key, null);

        await Sut().CheckAsync([roleMissing], CancellationToken.None);
        await Sut().CheckAsync([templateMissing], CancellationToken.None);
        await Sut().CheckAsync([fine], CancellationToken.None);

        roleMissing.BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        roleMissing.BlockedValues!["kind"]!.GetValue<string>().Should().Be("role");
        roleMissing.BlockedValues["name"]!.GetValue<string>().Should().Be("auditor");
        templateMissing.BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        templateMissing.BlockedValues!["kind"]!.GetValue<string>().Should().Be("mail template");
        templateMissing.BlockedValues["name"]!.GetValue<string>().Should().Be("Gone");
        fine.IsBlocked.Should().BeFalse();
    }

    [Fact]
    public async Task Update_saves_through_iam_with_the_template_found_here_by_name()
    {
        var sut = Sut();
        var existing = (await sut.FindAsync([MfaTransferItems.Key], CancellationToken.None))[0];

        await sut.UpdateAsync(existing, Item(), CancellationToken.None);

        _saved.Should().ContainSingle().Which.ToJsonString().Should().Be(
            """{"enableMfa":true,"userMfaType":[1,2],"requireMfaForAllUsers":true,"mfaRequiredRoles":["admin"],"mfaExemptRoles":[],"allowUserOptOut":false,"allowBackupCodes":true,"backupCodesCount":10,"mfaTemplate":{"templateName":"MFA code","templateId":"t9"}}""");
    }

    [Fact]
    public async Task Create_saves_too_and_without_a_template_leaves_iams_template()
    {
        var id = await Sut().CreateAsync(Item(template: null), CancellationToken.None);

        id.Should().Be(MfaTransferItems.Key);
        _saved.Should().ContainSingle().Which.ContainsKey("mfaTemplate").Should().BeFalse();
    }

    [Fact]
    public async Task A_save_iam_refuses_is_a_validation_failure()
    {
        _iam.Setup(i => i.SaveMfaConfigAsync(It.IsAny<JsonObject>(), It.IsAny<CancellationToken>())).ReturnsAsync(new IamTransferResult(false));

        var act = () => Sut().CreateAsync(Item(), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ValidationFailed);
    }
    [Fact]
    public async Task Iams_refusal_while_api_verification_rules_need_mfa_fails_the_item_with_the_code_and_count()
    {
        _iam.Setup(i => i.SaveMfaConfigAsync(It.IsAny<JsonObject>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IamTransferResult(false, Errors: new Dictionary<string, string> { [IamTransferClient.MfaRequiredByApiRules] = "4" }));

        var act = () => Sut().CreateAsync(Item(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        refusal.Code.Should().Be("mfa_required_by_api_rules");
        refusal.Status.Should().Be(409);
        refusal.Values!["count"].Should().Be("4");
    }
}
