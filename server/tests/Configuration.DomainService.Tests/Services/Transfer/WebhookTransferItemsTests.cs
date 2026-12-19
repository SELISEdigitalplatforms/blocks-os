using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Configuration.DomainService.Actions;
using Configuration.DomainService.Shared.Services;
using Configuration.DomainService.Webhooks;
using Configuration.DomainService.Webhooks.Transfer;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Webhooks in a transfer file (story #258): no secret out, name keys, action check, inactive create, kept secret and state on update.</summary>
public sealed class WebhookTransferItemsTests
{
    private static readonly Dictionary<string, string> NoPayload = [];

    private readonly Mock<IWebhookService> _webhooks = new();
    private readonly Mock<IActionsService> _actions = new();
    private readonly List<SaveWebhookRequest> _saved = [];
    private readonly List<WebhookView> _here =
    [
        View("w1", "Billing", "https://hooks.example.com/b", isActive: true, "iam.user.created"),
        View("w2", "Audit", "https://hooks.example.com/a", isActive: false, "iam.user.created", "old.action"),
    ];

    public WebhookTransferItemsTests()
    {
        _webhooks.Setup(w => w.GetsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _here);
        _webhooks.Setup(w => w.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string id, CancellationToken _) => _here.Find(w => w.Id == id) is { } found
                ? ServiceOutcome<WebhookView>.Ok(found)
                : ServiceOutcome<WebhookView>.NotFound(WebhookErrorCodes.WebhookNotFound));
        _webhooks.Setup(w => w.SaveAsync(It.IsAny<SaveWebhookRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SaveWebhookRequest, CancellationToken>((r, _) => _saved.Add(r))
            .ReturnsAsync((SaveWebhookRequest r, CancellationToken _) => ServiceOutcome<WebhookView>.Ok(View(r.Id ?? "new-id", r.Name, r.Url, r.IsActive)));
        _actions.Setup(a => a.GetsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new ActionView("iam.user.created", "User created", "iam", NoPayload, Workflow: false, Function: false, Webhook: true),
            new ActionView("iam.user.deleted", "User deleted", "iam", NoPayload, Workflow: true, Function: false, Webhook: false),
        ]);
    }

    private static WebhookView View(string id, string name, string url, bool isActive, params string[] actions) =>
        new(id, name, url, isActive, actions, SecretSet: true, null, DateTime.UnixEpoch, "u1", 3, "x");

    private WebhookTransferItems Sut() => new(_webhooks.Object, _actions.Object);

    [Fact]
    public void The_signing_secret_is_a_secret_field()
    {
        new WebhookTransferArea().SecretFields.Should().Equal("secret");
    }

    [Fact]
    public async Task Export_writes_name_address_and_actions_only()
    {
        var items = await Sut().ExportAsync(["w2"], CancellationToken.None);

        items.Should().ContainSingle().Which.ToJsonString().Should().Be(
            """{"name":"Audit","url":"https://hooks.example.com/a","actions":["iam.user.created","old.action"]}""");
    }

    [Fact]
    public async Task Export_of_an_unknown_id_is_item_not_found()
    {
        var act = () => Sut().ExportAsync(["nope"], CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Names_match_in_any_case()
    {
        var sut = Sut();
        var key = sut.KeyOf(new JsonObject { ["name"] = " billing " });

        (await sut.FindAsync([key!], CancellationToken.None)).Should().ContainSingle().Which.Id.Should().Be("w1");
    }

    [Fact]
    public async Task An_action_without_its_webhook_switch_here_is_blocked_unless_the_webhook_has_it()
    {
        var audit = (await Sut().FindAsync(["Audit"], CancellationToken.None))[0];
        var reviews = new List<TransferItemReview>
        {
            new(0, new JsonObject { ["name"] = "Audit", ["actions"] = new JsonArray("old.action") }, "Audit", audit),
            new(1, new JsonObject { ["name"] = "New", ["actions"] = new JsonArray("iam.user.created", "iam.user.deleted") }, "New", null),
        };

        await Sut().CheckAsync(reviews, CancellationToken.None);

        reviews[0].IsBlocked.Should().BeFalse();
        reviews[1].BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        reviews[1].BlockedValues!["name"]!.GetValue<string>().Should().Be("iam.user.deleted");
    }

    [Fact]
    public async Task Create_saves_the_typed_secret_and_makes_the_webhook_inactive()
    {
        var id = await Sut().CreateAsync(new JsonObject
        {
            ["name"] = "New",
            ["url"] = "https://hooks.example.com/n",
            ["actions"] = new JsonArray("iam.user.created"),
            ["secret"] = "typed-secret-value",
        }, CancellationToken.None);

        id.Should().Be("new-id");
        var saved = _saved.Should().ContainSingle().Subject;
        saved.Id.Should().BeNull();
        saved.IsActive.Should().BeFalse();
        saved.Secret.Should().Be("typed-secret-value");
        saved.Actions.Should().Equal("iam.user.created");
    }

    [Fact]
    public async Task Update_without_a_typed_secret_keeps_the_secret_and_the_active_state_here()
    {
        var billing = (await Sut().FindAsync(["Billing"], CancellationToken.None))[0];

        await Sut().UpdateAsync(billing, new JsonObject
        {
            ["name"] = "Billing",
            ["url"] = "https://hooks.example.com/b2",
            ["actions"] = new JsonArray("iam.user.created"),
        }, CancellationToken.None);

        var saved = _saved.Should().ContainSingle().Subject;
        saved.Id.Should().Be("w1");
        saved.Secret.Should().BeNull();
        saved.IsActive.Should().BeTrue();
        saved.Url.Should().Be("https://hooks.example.com/b2");
    }

    [Fact]
    public async Task A_save_the_service_refuses_is_a_validation_failure_naming_the_field()
    {
        _webhooks.Setup(w => w.SaveAsync(It.IsAny<SaveWebhookRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceOutcome<WebhookView>.BadRequest(WebhookErrorCodes.SecretRequired));

        var act = () => Sut().CreateAsync(new JsonObject { ["name"] = "New", ["url"] = "https://x", ["actions"] = new JsonArray("iam.user.created") }, CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("secret");
    }
}
