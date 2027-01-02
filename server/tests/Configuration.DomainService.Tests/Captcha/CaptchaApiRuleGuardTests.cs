using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Captcha.RequestModel;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.V3;
using Configuration.DomainService.Tests.ApiVerification;
using FluentAssertions;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Configuration.DomainService.Tests.Captcha;

/// <summary>
/// Spec §6.5: the usable captcha configuration and the refusal to remove the last one while rules need it
/// (C6, C7, P4), with no rule, one usable, two usable, an unusable first record and only the older document.
/// </summary>
[Collection(MongoIntegrationCollection.Name)]
public sealed class CaptchaApiRuleGuardTests : IDisposable
{
    private readonly SplitDatabaseContextProvider _db;
    private readonly List<KeyValueItem<CaptchaConfigResult>> _records = [];
    private readonly Mock<IKeyValueStore> _store = new();
    private readonly List<string> _secretCalls = [];
    private readonly FakeSecrets _secrets;
    private readonly FakeRuleStore _rules = new();

    public CaptchaApiRuleGuardTests(MongoIntegrationFixture fixture)
    {
        _db = new SplitDatabaseContextProvider(fixture.Client, fixture.Database, "captcha_guard_" + Guid.NewGuid().ToString("N")[..10]);
        _secrets = new FakeSecrets(_secretCalls);
        _store.Setup(s => s.GetAllAsync<CaptchaConfigResult>("captcha", null, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [.. _records]);
    }

    public void Dispose() => _db.Drop();

    private CaptchaUsability Usability() => new(_store.Object, _db, _secrets, new RecordingLogger<CaptchaUsability>());

    private CaptchaApiRuleGuard Guard() => new(_rules, Usability());

    private string Record(string itemId, bool enabled = true, string provider = "recaptcha", string siteKey = "site", string? secretStatus = SecretStatuses.Active)
    {
        string? secretId = secretStatus is null ? null : _secrets.Add("value-" + itemId, secretStatus);
        _records.Add(new KeyValueItem<CaptchaConfigResult>(itemId, "captcha",
            new CaptchaConfigResult { IsEnable = enabled, Provider = provider, CaptchaKey = siteKey, SecretId = secretId },
            [], DateTime.UtcNow, DateTime.UtcNow, "u", "u", "default"));
        return itemId;
    }

    private Task OlderDocument(bool enabled, string? secret = "older-secret", string provider = "hcaptcha") =>
        _db.GetCollection<BsonDocument>("Secrets").InsertOneAsync(new BsonDocument
        {
            { "_id", Guid.NewGuid().ToString() },
            { "SecretKey", "captcha" },
            { "KeyValuePairs", new BsonDocument { { "isEnable", enabled ? "true" : "false" }, { "provider", provider }, { "captchaKey", "older-site" }, { "captchaSecret", (BsonValue?)secret ?? BsonNull.Value } } },
        });

    private static SaveCaptchaConfigRequest Disable(string id) =>
        new() { Id = id, IsEnable = false, Provider = "recaptcha", CaptchaKey = "site", CaptchaGenerator = "g" };

    // ---- usability ----

    [Theory]
    [InlineData("recaptcha", "site", SecretStatuses.Active, true)]
    [InlineData("HCaptcha", "site", SecretStatuses.Active, true)]
    [InlineData("other", "site", SecretStatuses.Active, false)]
    [InlineData("recaptcha", " ", SecretStatuses.Active, false)]
    [InlineData("recaptcha", "site", SecretStatuses.Locked, false)]
    [InlineData("recaptcha", "site", "deleted", false)]
    [InlineData("recaptcha", "site", null, false)]
    public async Task The_first_enabled_record_must_be_complete(string provider, string siteKey, string? secretStatus, bool usable)
    {
        Record("b", provider: provider, siteKey: siteKey, secretStatus: secretStatus);

        (await Usability().IsUsableAsync(await Usability().ReadRecordsAsync(CancellationToken.None), CancellationToken.None)).Should().Be(usable);
    }

    [Fact]
    public async Task An_incomplete_first_enabled_record_is_not_skipped()
    {
        Record("b");
        Record("a", provider: "other");
        Record("0", enabled: false);

        (await Usability().IsUsableAsync(await Usability().ReadRecordsAsync(CancellationToken.None), CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task Without_an_enabled_record_the_older_document_counts_when_enabled_and_complete()
    {
        Record("a", enabled: false);
        await OlderDocument(enabled: true);

        (await Usability().IsUsableAsync(await Usability().ReadRecordsAsync(CancellationToken.None), CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public async Task A_disabled_older_document_or_one_without_a_secret_does_not_count()
    {
        await OlderDocument(enabled: false);
        (await Usability().IsUsableAsync([], CancellationToken.None)).Should().BeFalse();

        await _db.GetCollection<BsonDocument>("Secrets").DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await OlderDocument(enabled: true, secret: null);
        (await Usability().IsUsableAsync([], CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public void The_older_document_reads_text_or_boolean_values()
    {
        CaptchaUsability.OlderOf(new BsonDocument("KeyValuePairs", new BsonDocument { { "isEnable", true }, { "provider", "recaptcha" }, { "captchaKey", "k" }, { "captchaSecret", "s" } }))
            .Should().Be(new OlderCaptchaDocument(true, "recaptcha", "k", true));
        CaptchaUsability.OlderOf(new BsonDocument("KeyValuePairs", "not a map")).Should().BeNull();
        CaptchaUsability.OlderOf(null).Should().BeNull();
    }

    // ---- the guard ----

    [Fact]
    public async Task Without_a_rule_that_needs_captcha_the_guard_makes_one_read_only()
    {
        Record("a");
        _rules.With("os.secret.set", mfa: true);

        await Guard().EnsureDeleteAllowedAsync("a", CancellationToken.None);
        await Guard().EnsureSaveAllowedAsync(Disable("a"), null, CancellationToken.None);

        _rules.Operations.Should().Equal("count", "count");
        _store.Invocations.Should().BeEmpty();
        _secretCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Disabling_or_deleting_the_only_usable_configuration_is_refused_with_the_rule_count()
    {
        Record("a");
        _rules.With("os.secret.set", captcha: true).With("os.secret.rotate", captcha: true).With("os.mail.send", captcha: true).With("os.other", mfa: true);

        (await FluentActions.Awaiting(() => Guard().EnsureSaveAllowedAsync(Disable("a"), null, CancellationToken.None))
            .Should().ThrowAsync<CaptchaRequiredByApiRulesException>()).Which.Count.Should().Be(3);
        (await FluentActions.Awaiting(() => Guard().EnsureDeleteAllowedAsync("a", CancellationToken.None))
            .Should().ThrowAsync<CaptchaRequiredByApiRulesException>()).Which.Count.Should().Be(3);
    }

    [Fact]
    public async Task With_a_second_usable_configuration_the_change_is_allowed()
    {
        Record("a");
        Record("b");
        _rules.With("os.secret.set", captcha: true);

        await FluentActions.Awaiting(() => Guard().EnsureSaveAllowedAsync(Disable("a"), null, CancellationToken.None)).Should().NotThrowAsync();
        await FluentActions.Awaiting(() => Guard().EnsureDeleteAllowedAsync("a", CancellationToken.None)).Should().NotThrowAsync();
    }

    [Fact]
    public async Task When_nothing_is_usable_before_the_change_it_is_allowed()
    {
        Record("a", provider: "other");
        Record("b");
        _rules.With("os.secret.set", captcha: true);

        await FluentActions.Awaiting(() => Guard().EnsureDeleteAllowedAsync("b", CancellationToken.None)).Should().NotThrowAsync();
        await FluentActions.Awaiting(() => Guard().EnsureSaveAllowedAsync(Disable("b"), null, CancellationToken.None)).Should().NotThrowAsync();
    }

    [Fact]
    public async Task With_only_the_older_document_record_changes_are_allowed_while_it_stays_usable()
    {
        await OlderDocument(enabled: true);
        Record("a", enabled: false);
        _rules.With("os.secret.set", captcha: true);

        await Guard().EnsureDeleteAllowedAsync("a", CancellationToken.None);
        // Enabling an incomplete record would hide the older document from the shared check.
        await FluentActions.Awaiting(() => Guard().EnsureSaveAllowedAsync(
                new SaveCaptchaConfigRequest { Id = "a", IsEnable = true, Provider = "other", CaptchaKey = "k" }, null, CancellationToken.None))
            .Should().ThrowAsync<CaptchaRequiredByApiRulesException>();
    }

    [Fact]
    public async Task A_save_that_sends_a_new_secret_value_counts_that_secret_as_active()
    {
        Record("a");
        _rules.With("os.secret.set", captcha: true);
        var existing = new CaptchaConfigResult { SecretId = "gone" };

        await Guard().EnsureSaveAllowedAsync(
            new SaveCaptchaConfigRequest { Id = "a", IsEnable = true, Provider = "hcaptcha", CaptchaKey = "new-site", CaptchaSecret = "new value" },
            existing, CancellationToken.None);
        await FluentActions.Awaiting(() => Guard().EnsureSaveAllowedAsync(
                new SaveCaptchaConfigRequest { Id = "a", IsEnable = true, Provider = "hcaptcha", CaptchaKey = "new-site" }, existing, CancellationToken.None))
            .Should().ThrowAsync<CaptchaRequiredByApiRulesException>();
    }

    [Fact]
    public async Task A_new_enabled_but_incomplete_record_is_refused_because_it_may_sort_first()
    {
        Record("a");
        _rules.With("os.secret.set", captcha: true);

        await FluentActions.Awaiting(() => Guard().EnsureSaveAllowedAsync(
                new SaveCaptchaConfigRequest { IsEnable = true, Provider = "recaptcha", CaptchaKey = "" }, null, CancellationToken.None))
            .Should().ThrowAsync<CaptchaRequiredByApiRulesException>();
        await Guard().EnsureSaveAllowedAsync(
            new SaveCaptchaConfigRequest { IsEnable = true, Provider = "recaptcha", CaptchaKey = "k", CaptchaSecret = "v" }, null, CancellationToken.None);
    }

    // ---- reCAPTCHA v3 (blocks-os#653 §6.4, §6.5) ----

    private CaptchaV3ConfigServiceTests.CountingV3Store? _v3Counter;

    private CaptchaUsability UsabilityWithV3()
    {
        _v3Counter ??= new CaptchaV3ConfigServiceTests.CountingV3Store(new CaptchaV3Store(_store.Object, _db));
        return new(_store.Object, _db, _secrets, new RecordingLogger<CaptchaUsability>(), _v3Counter);
    }

    private CaptchaApiRuleGuard GuardWithV3() => new(_rules, UsabilityWithV3());

    /// <summary>The v3 row: "none", "off", "on" (usable), "unusable" (on, secret archived) or "damaged".</summary>
    private async Task V3(string state)
    {
        if (state == "none") return;
        BsonValue value = state == "damaged"
            ? BsonNull.Value
            : new BsonDocument
            {
                { "IsEnable", state != "off" },
                { "CaptchaKey", "v3-site" },
                { "SecretId", _secrets.Add("v3", state == "unusable" ? "deleted" : SecretStatuses.Active) },
                { "Threshold", 0.5 },
            };
        await _db.GetCollection<BsonDocument>("KeyValueStores").InsertOneAsync(new BsonDocument { { "_id", "v3-1" }, { "Key", "captcha-v3" }, { "Value", value } });
    }

    [Theory]
    [InlineData("none", true, true)]
    [InlineData("none", false, false)]
    [InlineData("off", true, true)]
    [InlineData("off", false, false)]
    [InlineData("on", true, true)]
    [InlineData("on", false, true)]
    [InlineData("unusable", true, false)]
    [InlineData("unusable", false, false)]
    [InlineData("damaged", true, false)]
    [InlineData("damaged", false, false)]
    public async Task Captcha_is_configured_when_the_version_that_would_be_checked_is_usable(string v3, bool todayUsable, bool configured)
    {
        await V3(v3);
        Record("a", secretStatus: todayUsable ? SecretStatuses.Active : "deleted");

        (await UsabilityWithV3().IsConfiguredAsync(CancellationToken.None)).Should().Be(configured);
    }

    [Fact]
    public async Task With_v3_on_the_configured_check_does_not_read_todays_configuration()
    {
        await V3("on");

        (await UsabilityWithV3().IsConfiguredAsync(CancellationToken.None)).Should().BeTrue();

        _store.Invocations.Should().BeEmpty();
        _v3Counter!.Reads.Should().Be(1);
    }

    [Fact]
    public async Task With_v3_off_the_configured_check_costs_one_read_more_than_before()
    {
        await V3("off");
        Record("a");

        await UsabilityWithV3().IsConfiguredAsync(CancellationToken.None);

        _v3Counter!.Reads.Should().Be(1);
        _store.Invocations.Should().ContainSingle();
    }

    [Theory]
    [InlineData("on", false)]
    [InlineData("off", true)]
    [InlineData("none", true)]
    [InlineData("unusable", true)]
    [InlineData("damaged", true)]
    public async Task Todays_last_usable_configuration_may_go_only_while_v3_is_on_and_usable(string v3, bool refused)
    {
        await V3(v3);
        Record("a");
        _rules.With("os.secret.set", captcha: true).With("os.secret.rotate", captcha: true);

        var delete = () => GuardWithV3().EnsureDeleteAllowedAsync("a", CancellationToken.None);
        var disable = () => GuardWithV3().EnsureSaveAllowedAsync(Disable("a"), null, CancellationToken.None);

        foreach (var act in new[] { delete, disable })
        {
            if (refused) (await act.Should().ThrowAsync<CaptchaRequiredByApiRulesException>()).Which.Count.Should().Be(2);
            else await act.Should().NotThrowAsync();
        }
    }

    [Fact]
    public async Task A_change_of_todays_configuration_without_a_rule_that_needs_captcha_reads_nothing_more()
    {
        await V3("on");
        Record("a");

        await GuardWithV3().EnsureDeleteAllowedAsync("a", CancellationToken.None);
        await GuardWithV3().EnsureSaveAllowedAsync(Disable("a"), null, CancellationToken.None);

        _rules.Operations.Should().Equal("count", "count");
        (_v3Counter?.Reads ?? 0).Should().Be(0);
        _store.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_change_that_keeps_todays_configuration_usable_does_not_read_v3()
    {
        Record("a");
        Record("b");
        _rules.With("os.secret.set", captcha: true);

        await GuardWithV3().EnsureDeleteAllowedAsync("a", CancellationToken.None);

        (_v3Counter?.Reads ?? 0).Should().Be(0);
    }

    [Theory]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    public async Task Switching_v3_off_or_deleting_it_while_on_needs_a_usable_configuration_of_today(bool onBefore, bool onAfter, bool todayUsable, bool refused)
    {
        Record("a", secretStatus: todayUsable ? SecretStatuses.Active : "deleted");

        var act = () => GuardWithV3().EnsureV3ChangeAllowedAsync(onBefore, onAfter, 3, CancellationToken.None);

        if (refused) (await act.Should().ThrowAsync<CaptchaRequiredByApiRulesException>()).Which.Count.Should().Be(3);
        else await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Without_a_rule_that_needs_captcha_a_v3_change_reads_nothing()
    {
        await GuardWithV3().EnsureV3ChangeAllowedAsync(true, false, 0, CancellationToken.None);

        _store.Invocations.Should().BeEmpty();
        _secretCalls.Should().BeEmpty();
    }
}
