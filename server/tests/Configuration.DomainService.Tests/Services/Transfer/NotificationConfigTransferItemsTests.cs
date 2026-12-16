using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Notification.Transfer;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Notification configurations in a transfer file (story #258): export without user ids, exact name keys, built-ins, writes.</summary>
public sealed class NotificationConfigTransferItemsTests
{
    private readonly Mock<IConfigurationService> _configurations = new();
    private readonly Mock<INotificationPushOptionsService> _pushOptions = new();
    private readonly List<NotificationConfiguration> _here = [];
    private readonly List<SaveNotificationConfigurationRequest> _saved = [];

    public NotificationConfigTransferItemsTests()
    {
        _here.Add(new NotificationConfiguration
        {
            ItemId = "n1",
            Name = "order-shipped",
            NotifyMethod = "OrderShipped",
            ChannelToNotify = NotifierTypes.SignalR,
            NotificationType = NotificationReceiverTypes.UserSpecificReceiverType,
            EnablePersistence = true,
            Importance = NotificationImportance.High,
            Audience = new NotificationAudience { Level = NotificationAudienceLevel.Selected, UserIds = ["u1"], Roles = ["admin"] },
            PushEnabled = true,
            PushTemplate = new NotificationPushTemplate { TitleKey = "T", BodyKey = "B" },
        });
        _here.Add(new NotificationConfiguration { ItemId = "n2", Name = "os-project-created", NotifyMethod = "ProjectCreated", IsBuiltIn = true });
        _configurations.Setup(c => c.GetNotificationConfigurationsAsync(It.IsAny<GetNotificationConfigurationsRequest>()))
            .ReturnsAsync(() => new GetNotificationConfigurationsResponse { Configurations = [.. _here], TotalCount = _here.Count, IsSuccess = true });
        _configurations.Setup(c => c.GetNotificationConfigurationAsync(It.IsAny<GetNotificationConfigurationRequest>()))
            .ReturnsAsync((GetNotificationConfigurationRequest r) => _here.FirstOrDefault(n => n.ItemId == r.ItemId) is { } found
                ? NotificationConfigurationDetail.From(found, null)
                : null);
        _configurations.Setup(c => c.SaveNotificationConfigurationAsync(It.IsAny<SaveNotificationConfigurationRequest>()))
            .Callback<SaveNotificationConfigurationRequest>(r =>
            {
                _saved.Add(r);
                if (!r.IsUpdateRequest) _here.Add(new NotificationConfiguration { ItemId = "new-id", Name = r.Name, NotifyMethod = r.NotifyMethod });
            })
            .ReturnsAsync(new BaseResponse { IsSuccess = true });
        _pushOptions.Setup(p => p.GetAsync("order-shipped")).ReturnsAsync(new NotificationPushOptionsRecord
        {
            ConfigName = "order-shipped",
            Platforms = ["android", "web"],
            WebLink = "https://app/orders",
        });
    }

    private NotificationConfigTransferItems Sut() => new(_configurations.Object, _pushOptions.Object);

    [Fact]
    public async Task Export_leaves_out_built_ins_and_user_ids()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Should().ContainSingle();
        items[0].ToJsonString().Should().Be(
            """{"name":"order-shipped","notifyMethod":"OrderShipped","channelToNotify":"SignalR","notificationType":"UserSpecificReceiverType","enablePersistence":true,"importance":"High","audience":{"level":"Selected","roles":["admin"]},"liveEnabled":true,"pushEnabled":true,"pushTemplate":{"titleKey":"T","bodyKey":"B"},"pushPlatforms":["android","web"],"pushOptions":{"webLink":"https://app/orders"}}""");
    }

    [Fact]
    public async Task Export_of_a_built_in_id_is_item_not_found()
    {
        var act = () => Sut().ExportAsync(["n2"], CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Keys_are_the_exact_name_and_built_ins_are_marked()
    {
        var sut = Sut();

        sut.KeyOf(new JsonObject { ["name"] = " " }).Should().BeNull();
        (await sut.FindAsync(["ORDER-SHIPPED"], CancellationToken.None)).Should().BeEmpty();
        (await sut.FindAsync(["os-project-created"], CancellationToken.None)).Single().BuiltIn.Should().BeTrue();
    }

    [Fact]
    public async Task Create_sends_every_field_and_answers_the_new_id()
    {
        var item = new JsonObject
        {
            ["name"] = "invoice-due",
            ["notifyMethod"] = "InvoiceDue",
            ["notificationType"] = "BroadcastReceiverType",
            ["kind"] = "alert",
            ["audience"] = new JsonObject { ["level"] = "AllUsers", ["userIds"] = new JsonArray("x") },
        };

        var id = await Sut().CreateAsync(item, CancellationToken.None);

        id.Should().Be("new-id");
        var saved = _saved.Single();
        saved.IsUpdateRequest.Should().BeFalse();
        saved.NotificationType.Should().Be(NotificationReceiverTypes.BroadcastReceiverType);
        saved.Kind.Should().Be(NotificationKind.Alert);
        saved.Audience!.Level.Should().Be(NotificationAudienceLevel.AllUsers);
        saved.Audience.UserIds.Should().BeEmpty();
        saved.Description.Should().BeEmpty();
        saved.LiveEnabled.Should().BeTrue();
        saved.PushEnabled.Should().BeFalse();
        saved.PushTemplate.Should().BeNull();
        saved.PushPlatforms.Should().BeNull();
        saved.IsBuiltIn.Should().BeNull();
    }

    [Fact]
    public async Task Update_keeps_the_user_ids_here_and_clears_push_options_the_file_lacks()
    {
        var sut = Sut();
        var found = (await sut.FindAsync(["order-shipped"], CancellationToken.None)).Single();

        await sut.UpdateAsync(found, new JsonObject
        {
            ["name"] = "order-shipped",
            ["notifyMethod"] = "OrderShipped",
            ["audience"] = new JsonObject { ["level"] = "Selected", ["roles"] = new JsonArray("support") },
        }, CancellationToken.None);

        var saved = _saved.Single();
        saved.IsUpdateRequest.Should().BeTrue();
        saved.Audience!.UserIds.Should().Equal("u1");
        saved.Audience.Roles.Should().Equal("support");
        saved.PushTemplate.Should().NotBeNull();
        saved.PushTemplate!.TitleKey.Should().BeEmpty();
        saved.PushPlatforms.Should().BeEmpty();
        saved.PushOptions.Should().NotBeNull();
    }

    [Fact]
    public async Task An_unknown_enum_value_is_a_validation_failure_naming_the_field()
    {
        var act = () => Sut().CreateAsync(new JsonObject { ["name"] = "x", ["scope"] = "Everywhere" }, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Values!["field"].Should().Be("scope");
    }

    [Fact]
    public async Task A_save_the_service_refuses_is_a_validation_failure_naming_the_field()
    {
        _configurations.Setup(c => c.SaveNotificationConfigurationAsync(It.IsAny<SaveNotificationConfigurationRequest>()))
            .ReturnsAsync(new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["Audience"] = "Notification_Audience_Not_Allowed" } });

        var act = () => Sut().CreateAsync(new JsonObject { ["name"] = "x", ["notifyMethod"] = "X" }, CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("audience");
    }
}
