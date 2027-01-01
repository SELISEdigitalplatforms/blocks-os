using System.Text.Json;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.ApiVerification;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;

namespace Configuration.DomainService.Tests.ApiVerification;

/// <summary>Spec §6.4 save checks one by one and in order, list and get, orphan rules, options, delete (H2-H5, H13, C1, C5, C15, P2, P3).</summary>
public sealed class ApiVerificationServiceTests : IDisposable
{
    private readonly FakeCatalog _catalog = new();
    private readonly FakeRuleStore _rules = new();
    private readonly FakeCaptchaUsability _captcha = new();
    private readonly FakeMfaAvailability _mfa = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));

    public ApiVerificationServiceTests() => TestBlocksContext.Set("tenant-a", "admin-1", "org-1");

    public void Dispose() => TestBlocksContext.Clear();

    private ApiVerificationService Service() => new(_catalog, _rules, _captcha, _mfa, _time);

    private static SaveApiVerificationRuleRequest Save(string? name, bool captcha = false, bool mfa = false, bool userless = false, bool background = false) =>
        new() { ApiName = name, RequireCaptcha = captcha, RequireMfa = mfa, AllowUserless = userless, AllowBackground = background };

    private void ExpectNothingWritten() => _rules.Operations.Should().NotContain(["record", "save", "delete"]);

    // ---- list and get ----

    [Fact]
    public async Task List_shows_every_catalog_api_with_its_rule_and_all_off_without_one()
    {
        _catalog.With("os.secret.get-value").With("iam.user.update", service: "blocks-iam", mfa: false);
        _rules.With("OS.SECRET.GET-VALUE", mfa: true, background: true);

        var list = await Service().ListAsync(CancellationToken.None);

        list.CaptchaAvailable.Should().BeTrue();
        list.MfaAvailable.Should().BeTrue();
        list.Apis.Should().HaveCount(2);
        var first = list.Apis[0];
        first.Should().BeEquivalentTo(new ApiVerificationItem
        {
            ApiName = "os.secret.get-value", Service = "blocks-os-net-react", SupportsCaptcha = true, SupportsMfa = true,
            InCatalog = true, RequireMfa = true, AllowBackground = true,
        });
        list.Apis[1].Should().BeEquivalentTo(new ApiVerificationItem
        {
            ApiName = "iam.user.update", Service = "blocks-iam", SupportsCaptcha = true, InCatalog = true,
        });
    }

    [Fact]
    public async Task List_adds_rules_whose_api_left_the_catalog_without_any_support()
    {
        _catalog.With("os.secret.set");
        _rules.With("os.mail.send", captcha: true);

        var list = await Service().ListAsync(CancellationToken.None);

        list.Apis.Should().ContainSingle(a => a.ApiName == "os.mail.send").Which.Should().BeEquivalentTo(new ApiVerificationItem
        {
            ApiName = "os.mail.send", Service = "blocks-os-net-react", InCatalog = false, RequireCaptcha = true,
        });
    }

    [Fact]
    public async Task List_reports_captcha_and_mfa_availability()
    {
        _captcha.Usable = false;
        _mfa.Enabled = false;

        var list = await Service().ListAsync(CancellationToken.None);

        list.CaptchaAvailable.Should().BeFalse();
        list.MfaAvailable.Should().BeFalse();
        list.Apis.Should().BeEmpty();
    }

    [Fact]
    public async Task List_reads_the_catalog_and_the_rules_once_whatever_the_number_of_apis()
    {
        for (var i = 0; i < 40; i++) _catalog.With($"os.api.n{i}");
        for (var i = 0; i < 10; i++) _rules.With($"os.api.n{i}", captcha: true);

        await Service().ListAsync(CancellationToken.None);

        _catalog.Reads.Should().Be(1);
        _rules.Operations.Should().Equal("list");
        _captcha.Reads.Should().Be(1);
        _mfa.Reads.Should().Be(1);
    }

    [Fact]
    public async Task List_fails_when_the_catalog_cannot_be_read()
    {
        _catalog.Throws = new TimeoutException("catalog");

        var act = () => Service().ListAsync(CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task Get_answers_one_api_by_name_ignoring_case_and_spaces()
    {
        _catalog.With("os.secret.rotate");
        _rules.With("os.secret.rotate", captcha: true);

        var outcome = await Service().GetAsync("  OS.Secret.Rotate ", CancellationToken.None);

        outcome.IsOk.Should().BeTrue();
        outcome.Value!.ApiName.Should().Be("os.secret.rotate");
        outcome.Value.RequireCaptcha.Should().BeTrue();
    }

    [Theory]
    [InlineData(null, OutcomeStatus.BadRequest, ApiVerificationErrorCodes.ApiNameRequired)]
    [InlineData(" ", OutcomeStatus.BadRequest, ApiVerificationErrorCodes.ApiNameRequired)]
    [InlineData("os.unknown", OutcomeStatus.NotFound, ApiVerificationErrorCodes.ApiNotFound)]
    public async Task Get_refuses_a_missing_or_unknown_name(string? name, OutcomeStatus status, string code)
    {
        var outcome = await Service().GetAsync(name, CancellationToken.None);

        outcome.Status.Should().Be(status);
        outcome.ErrorCode.Should().Be(code);
    }

    [Fact]
    public async Task Get_fails_when_the_catalog_cannot_be_read()
    {
        _catalog.Throws = new TimeoutException("catalog");

        var act = () => Service().GetAsync("os.secret.set", CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    // ---- save checks, in order ----

    [Fact]
    public async Task Save_needs_an_api_name_first()
    {
        var outcome = await Service().SaveAsync(Save(" "), CancellationToken.None);

        outcome.Status.Should().Be(OutcomeStatus.BadRequest);
        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.ApiNameRequired);
        _catalog.Reads.Should().Be(0);
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Save_needs_at_least_one_check_before_the_api_is_looked_up()
    {
        var outcome = await Service().SaveAsync(Save("os.unknown", userless: true), CancellationToken.None);

        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.CheckRequired);
        outcome.Status.Should().Be(OutcomeStatus.BadRequest);
        _catalog.Reads.Should().Be(0);
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Save_refuses_an_api_neither_in_the_catalog_nor_with_a_rule()
    {
        var outcome = await Service().SaveAsync(Save("os.unknown", captcha: true), CancellationToken.None);

        outcome.Status.Should().Be(OutcomeStatus.NotFound);
        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.ApiNotFound);
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Save_refuses_a_check_the_catalog_entry_does_not_support()
    {
        _catalog.With("os.secret.set", captcha: true, mfa: false);
        _captcha.Usable = false;

        var outcome = await Service().SaveAsync(Save("os.secret.set", mfa: true), CancellationToken.None);

        outcome.Status.Should().Be(OutcomeStatus.BadRequest);
        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.CheckNotSupported);
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Save_refuses_an_option_on_a_public_api_before_the_configuration_checks()
    {
        _catalog.With("os.public.signup", isPublic: true);
        _captcha.Usable = false;

        var outcome = await Service().SaveAsync(Save("os.public.signup", captcha: true, userless: true), CancellationToken.None);

        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.OptionNotSupported);
        outcome.Status.Should().Be(OutcomeStatus.BadRequest);
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Save_refuses_captcha_without_a_usable_configuration()
    {
        _catalog.With("os.secret.set");
        _captcha.Usable = false;
        _mfa.Enabled = false;

        var outcome = await Service().SaveAsync(Save("os.secret.set", captcha: true, mfa: true), CancellationToken.None);

        outcome.Status.Should().Be(OutcomeStatus.Conflict);
        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.CaptchaNotConfigured);
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Save_refuses_mfa_while_mfa_is_not_enabled()
    {
        _catalog.With("os.secret.set");
        _mfa.Enabled = false;

        var outcome = await Service().SaveAsync(Save("os.secret.set", mfa: true), CancellationToken.None);

        outcome.Status.Should().Be(OutcomeStatus.Conflict);
        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.MfaNotEnabled);
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Save_does_not_test_a_check_that_was_already_on_so_the_other_can_go_off()
    {
        _catalog.With("os.secret.set", captcha: true, mfa: true);
        _rules.With("os.secret.set", captcha: true, mfa: true);
        _captcha.Usable = false;
        _mfa.Enabled = false;

        var outcome = await Service().SaveAsync(Save("os.secret.set", captcha: true), CancellationToken.None);

        outcome.IsOk.Should().BeTrue();
        _rules.Rules[ApiVerificationRule.KeyOf("os.secret.set")].RequireMfa.Should().BeFalse();
        _captcha.Reads.Should().Be(0);
        _mfa.Reads.Should().Be(0);
    }

    // ---- save results ----

    [Fact]
    public async Task Save_stores_the_whole_rule_with_names_from_the_catalog_and_both_options_off()
    {
        _catalog.With("os.secret.get-value");

        var outcome = await Service().SaveAsync(Save("OS.SECRET.GET-VALUE", mfa: true), CancellationToken.None);

        outcome.IsOk.Should().BeTrue();
        outcome.Value.Should().BeEquivalentTo(new ApiVerificationItem
        {
            ApiName = "os.secret.get-value", Service = "blocks-os-net-react", SupportsCaptcha = true, SupportsMfa = true,
            InCatalog = true, RequireMfa = true,
        });
        var rule = _rules.Rules[ApiVerificationRule.KeyOf("os.secret.get-value")];
        rule.ApiName.Should().Be("os.secret.get-value");
        rule.ApiNameKey.Should().Be("os.secret.get-value");
        rule.Service.Should().Be("blocks-os-net-react");
        rule.AllowUserless.Should().BeFalse();
        rule.AllowBackground.Should().BeFalse();
        rule.LastUpdatedBy.Should().Be("admin-1");
        rule.LastUpdatedDate.Should().Be(_time.GetUtcNow().UtcDateTime);
    }

    [Fact]
    public async Task Save_changes_an_option_and_list_returns_it()
    {
        _catalog.With("os.secret.set");
        _rules.With("os.secret.set", captcha: true);
        _captcha.Usable = false;

        (await Service().SaveAsync(Save("os.secret.set", captcha: true, background: true), CancellationToken.None)).IsOk.Should().BeTrue();

        var item = (await Service().ListAsync(CancellationToken.None)).Apis.Single();
        item.AllowBackground.Should().BeTrue();
        item.AllowUserless.Should().BeFalse();
        item.RequireCaptcha.Should().BeTrue();
    }

    [Fact]
    public async Task Save_keeps_the_creation_stamp_of_an_existing_rule()
    {
        _catalog.With("os.secret.set");
        _rules.With("os.secret.set", captcha: true);

        await Service().SaveAsync(Save("os.secret.set", captcha: true, mfa: true), CancellationToken.None);

        var rule = _rules.Rules[ApiVerificationRule.KeyOf("os.secret.set")];
        rule.CreatedBy.Should().Be("first-admin");
        rule.CreatedDate.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Save_lets_an_api_that_left_the_catalog_only_switch_off()
    {
        _rules.With("os.mail.send", captcha: true, mfa: true, userless: true);

        (await Service().SaveAsync(Save("os.mail.send", captcha: true), CancellationToken.None)).IsOk.Should().BeTrue();
        var rule = _rules.Rules[ApiVerificationRule.KeyOf("os.mail.send")];
        rule.RequireMfa.Should().BeFalse();
        rule.AllowUserless.Should().BeFalse();
        rule.Service.Should().Be("blocks-os-net-react");

        (await Service().SaveAsync(Save("os.mail.send", captcha: true, mfa: true), CancellationToken.None))
            .ErrorCode.Should().Be(ApiVerificationErrorCodes.CheckNotSupported);
        (await Service().SaveAsync(Save("os.mail.send", captcha: true, background: true), CancellationToken.None))
            .ErrorCode.Should().Be(ApiVerificationErrorCodes.OptionNotSupported);
    }

    [Fact]
    public async Task Save_keeps_a_check_the_catalog_no_longer_offers_while_the_rule_has_it()
    {
        _catalog.With("os.secret.set", captcha: false, mfa: true);
        _rules.With("os.secret.set", captcha: true);

        var outcome = await Service().SaveAsync(Save("os.secret.set", captcha: true, userless: true), CancellationToken.None);

        outcome.IsOk.Should().BeTrue();
        outcome.Value!.SupportsCaptcha.Should().BeFalse();
        outcome.Value.RequireCaptcha.Should().BeTrue();
        outcome.Value.AllowUserless.Should().BeTrue();
    }

    [Fact]
    public async Task Save_makes_at_most_ten_database_operations()
    {
        _catalog.With("os.secret.set");
        _rules.With("os.secret.set", captcha: true);

        await Service().SaveAsync(Save("os.secret.set", captcha: true, mfa: true), CancellationToken.None);

        (_rules.Operations.Count + _catalog.Reads + _captcha.Reads + _mfa.Reads).Should().BeLessThanOrEqualTo(10);
    }

    // ---- change record ----

    [Fact]
    public async Task Save_writes_the_change_record_before_the_rule_with_who_when_and_the_old_and_new_choice()
    {
        _catalog.With("os.secret.set");
        _rules.With("os.secret.set", captcha: true);

        await Service().SaveAsync(Save("os.secret.set", captcha: true, mfa: true, userless: true), CancellationToken.None);

        _rules.Operations.Should().ContainInOrder("record", "save");
        var record = _rules.Records.Should().ContainSingle().Subject;
        record["Action"].AsString.Should().Be("api-verification-rule-save");
        record["ResourceType"].AsString.Should().Be("DataRecord");
        record["ResourceId"].AsString.Should().Be("api-verification-rule:os.secret.set");
        record["UserId"].AsString.Should().Be("admin-1");
        record["TenantId"].AsString.Should().Be("tenant-a");
        record["OrganizationId"].AsString.Should().Be("org-1");
        record["CreatedDate"].ToUniversalTime().Should().Be(_time.GetUtcNow().UtcDateTime);
        var detail = JsonSerializer.Deserialize<Dictionary<string, string>>(record["Detail"].AsString)!;
        detail["apiName"].Should().Be("os.secret.set");
        detail["service"].Should().Be("blocks-os-net-react");
        Flags(detail["old"]).Should().Equal(true, false, false, false);
        Flags(detail["new"]).Should().Equal(true, true, true, false);
    }

    [Fact]
    public async Task Save_of_a_new_rule_records_all_false_as_the_old_choice()
    {
        _catalog.With("os.secret.set");

        await Service().SaveAsync(Save("os.secret.set", captcha: true), CancellationToken.None);

        var detail = JsonSerializer.Deserialize<Dictionary<string, string>>(_rules.Records.Single()["Detail"].AsString)!;
        Flags(detail["old"]).Should().Equal(false, false, false, false);
    }

    [Fact]
    public async Task Save_changes_no_rule_when_the_change_record_cannot_be_written()
    {
        _catalog.With("os.secret.set");
        _rules.FailRecord = true;

        var act = () => Service().SaveAsync(Save("os.secret.set", captcha: true), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _rules.Rules.Should().BeEmpty();
        _rules.Operations.Should().NotContain("save");
    }

    [Fact]
    public async Task Save_removes_the_change_record_when_the_rule_write_fails()
    {
        _catalog.With("os.secret.set");
        _rules.FailWrite = true;

        var act = () => Service().SaveAsync(Save("os.secret.set", captcha: true), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("write failed");
        _rules.Records.Should().BeEmpty();
        _rules.Operations.Should().ContainInOrder("record", "save", "unrecord");
    }

    [Fact]
    public async Task Save_fails_when_the_catalog_cannot_be_read_and_saves_nothing()
    {
        _catalog.Throws = new TimeoutException("catalog");

        var act = () => Service().SaveAsync(Save("os.secret.set", captcha: true), CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        ExpectNothingWritten();
    }

    [Fact]
    public async Task Two_saves_one_after_the_other_leave_the_last_and_two_records()
    {
        _catalog.With("os.secret.set");

        await Service().SaveAsync(Save("os.secret.set", captcha: true), CancellationToken.None);
        await Service().SaveAsync(Save("os.secret.set", mfa: true), CancellationToken.None);

        var rule = _rules.Rules.Values.Should().ContainSingle().Subject;
        rule.RequireMfa.Should().BeTrue();
        rule.RequireCaptcha.Should().BeFalse();
        _rules.Records.Should().HaveCount(2);
    }

    // ---- delete ----

    [Fact]
    public async Task Delete_removes_the_rule_with_a_record_and_list_returns_all_four_false()
    {
        _catalog.With("os.secret.set");
        _rules.With("os.secret.set", captcha: true, userless: true, background: true);

        var outcome = await Service().DeleteAsync(new DeleteApiVerificationRuleRequest { ApiName = "Os.Secret.Set" }, CancellationToken.None);

        outcome.IsOk.Should().BeTrue();
        _rules.Rules.Should().BeEmpty();
        var record = _rules.Records.Single();
        record["Action"].AsString.Should().Be("api-verification-rule-delete");
        var detail = JsonSerializer.Deserialize<Dictionary<string, string>>(record["Detail"].AsString)!;
        Flags(detail["old"]).Should().Equal(true, false, true, true);
        Flags(detail["new"]).Should().Equal(false, false, false, false);
        var item = (await Service().ListAsync(CancellationToken.None)).Apis.Single();
        (item.RequireCaptcha || item.RequireMfa || item.AllowUserless || item.AllowBackground).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_without_a_rule_succeeds_and_writes_no_record()
    {
        var outcome = await Service().DeleteAsync(new DeleteApiVerificationRuleRequest { ApiName = "os.secret.set" }, CancellationToken.None);

        outcome.IsOk.Should().BeTrue();
        _rules.Records.Should().BeEmpty();
    }

    [Fact]
    public async Task Delete_needs_an_api_name()
    {
        var outcome = await Service().DeleteAsync(new DeleteApiVerificationRuleRequest(), CancellationToken.None);

        outcome.Status.Should().Be(OutcomeStatus.BadRequest);
        outcome.ErrorCode.Should().Be(ApiVerificationErrorCodes.ApiNameRequired);
    }

    [Fact]
    public async Task Delete_does_not_depend_on_the_catalog()
    {
        _catalog.Throws = new TimeoutException("catalog");
        _rules.With("os.secret.set", captcha: true);

        var outcome = await Service().DeleteAsync(new DeleteApiVerificationRuleRequest { ApiName = "os.secret.set" }, CancellationToken.None);

        outcome.IsOk.Should().BeTrue();
        _catalog.Reads.Should().Be(0);
    }

    [Fact]
    public async Task Delete_keeps_the_rule_when_the_record_cannot_be_written_and_removes_the_record_when_the_delete_fails()
    {
        _rules.With("os.secret.set", captcha: true);
        _rules.FailRecord = true;
        await FluentActions.Awaiting(() => Service().DeleteAsync(new DeleteApiVerificationRuleRequest { ApiName = "os.secret.set" }, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
        _rules.Rules.Should().ContainKey("os.secret.set");

        _rules.FailRecord = false;
        _rules.FailWrite = true;
        await FluentActions.Awaiting(() => Service().DeleteAsync(new DeleteApiVerificationRuleRequest { ApiName = "os.secret.set" }, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
        _rules.Records.Should().BeEmpty();
    }

    private static bool[] Flags(string json)
    {
        var flags = JsonSerializer.Deserialize<Dictionary<string, bool>>(json)!;
        return [flags["requireCaptcha"], flags["requireMfa"], flags["allowUserless"], flags["allowBackground"]];
    }
}
