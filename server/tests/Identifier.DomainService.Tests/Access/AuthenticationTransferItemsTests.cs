using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using FluentAssertions;
using Identifier.DomainService.Access.Transfer;
using Moq;

namespace Identifier.DomainService.Tests.Access;

/// <summary>A project's sign-in page template and authentication configuration in a transfer file, keyed by kind.</summary>
public sealed class AuthenticationTransferItemsTests
{
    private readonly Mock<IIamSettingsTransferClient> _iam = new();
    private readonly List<JsonObject> _savedTemplates = [];
    private readonly List<JsonObject> _savedConfigs = [];
    private JsonObject? _template = JsonNode.Parse("""{"branding":{"brandName":"Acme","logoUrlLight":null},"layout":{"showAnimationPanel":true}}""")!.AsObject();
    private JsonObject? _config = JsonNode.Parse(
        """
        {"itemId":"cfg1","refreshTokenValidForNumberMinutes":60,"accessTokenValidForNumberMinutes":15,"allowedGrantTypes":["password"],
         "publicCertificatePath":"https://source/cert","accountActionBaseUrl":"https://source.app","isOidcEnabled":true,
         "passwordStrengthCheckerRegex":null,"defaultLanguage":"de-CH","emailFirstSignIn":false}
        """)!.AsObject();

    public AuthenticationTransferItemsTests()
    {
        _iam.Setup(i => i.GetOidcTemplateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => (JsonObject?)_template?.DeepClone());
        _iam.Setup(i => i.GetAuthConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => (JsonObject?)_config?.DeepClone());
        _iam.Setup(i => i.SaveOidcTemplateAsync(It.IsAny<JsonObject>(), It.IsAny<CancellationToken>()))
            .Callback<JsonObject, CancellationToken>((body, _) => _savedTemplates.Add(body))
            .ReturnsAsync(new IamTransferResult(true));
        _iam.Setup(i => i.SaveAuthConfigAsync(It.IsAny<JsonObject>(), It.IsAny<CancellationToken>()))
            .Callback<JsonObject, CancellationToken>((body, _) => _savedConfigs.Add(body))
            .ReturnsAsync(new IamTransferResult(true));
    }

    private AuthenticationTransferItems Sut() => new(_iam.Object);

    [Fact]
    public async Task Export_writes_the_template_and_the_configuration_without_its_id_or_project_values()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"kind":"oidc-template","template":{"branding":{"brandName":"Acme","logoUrlLight":null},"layout":{"showAnimationPanel":true}}}""",
            """{"kind":"auth-config","refreshTokenValidForNumberMinutes":60,"accessTokenValidForNumberMinutes":15,"isOidcEnabled":true,"defaultLanguage":"de-CH","emailFirstSignIn":false}""");
    }

    [Fact]
    public async Task Items_are_keyed_by_kind_and_one_iam_has_not_got_is_not_here()
    {
        _template = null;
        _config = new JsonObject { ["itemId"] = null };
        var sut = Sut();

        sut.KeyOf(new JsonObject { ["kind"] = "oidc-template" }).Should().Be("oidc-template");
        sut.KeyOf(new JsonObject { ["kind"] = "auth-config" }).Should().Be("auth-config");
        sut.KeyOf(new JsonObject { ["kind"] = "mfa" }).Should().BeNull();
        (await sut.FindAsync(["oidc-template", "auth-config"], CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_template_item_without_its_template_is_blocked()
    {
        var empty = new TransferItemReview(0, new JsonObject { ["kind"] = "oidc-template" }, "oidc-template", null);
        var config = new TransferItemReview(1, new JsonObject { ["kind"] = "auth-config" }, "auth-config", null);

        await Sut().CheckAsync([empty, config], CancellationToken.None);

        empty.BlockedCode.Should().Be(DataTransferCodes.ValidationFailed);
        config.IsBlocked.Should().BeFalse();
    }

    [Fact]
    public async Task Update_puts_the_template_and_posts_the_configuration_with_the_id_here()
    {
        var sut = Sut();
        var here = await sut.FindAsync(["oidc-template", "auth-config"], CancellationToken.None);
        var template = JsonNode.Parse("""{"kind":"oidc-template","template":{"branding":{"brandName":"New"}}}""")!.AsObject();
        var config = JsonNode.Parse("""{"kind":"auth-config","accessTokenValidForNumberMinutes":30,"publicCertificatePath":"x"}""")!.AsObject();

        await sut.UpdateAsync(here.Single(e => e.Key == "oidc-template"), template, CancellationToken.None);
        await sut.UpdateAsync(here.Single(e => e.Key == "auth-config"), config, CancellationToken.None);

        _savedTemplates.Should().ContainSingle().Which.ToJsonString().Should().Be("""{"branding":{"brandName":"New"}}""");
        _savedConfigs.Should().ContainSingle().Which.ToJsonString().Should().Be("""{"accessTokenValidForNumberMinutes":30,"itemId":"cfg1"}""");
    }

    [Fact]
    public async Task Create_saves_a_new_configuration_with_a_new_id()
    {
        var id = await Sut().CreateAsync(new JsonObject { ["kind"] = "auth-config", ["isOidcEnabled"] = true }, CancellationToken.None);

        _savedConfigs.Should().ContainSingle().Which["itemId"]!.GetValue<string>().Should().Be(id).And.HaveLength(24);
    }

    [Fact]
    public async Task A_save_iam_refuses_is_a_validation_failure_naming_its_field()
    {
        _iam.Setup(i => i.SaveAuthConfigAsync(It.IsAny<JsonObject>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IamTransferResult(false, Errors: new Dictionary<string, string> { ["DefaultLanguage"] = "DefaultLanguage_Invalid_Format" }));

        var act = () => Sut().CreateAsync(new JsonObject { ["kind"] = "auth-config" }, CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("defaultLanguage");
    }
}
