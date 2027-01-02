using System.Text.Json;
using Blocks.Genesis;
using Blocks.Secrets;
using Blocks.TestSupport;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.V3;
using Configuration.DomainService.Shared.Secrets;
using Configuration.DomainService.Shared.Services;
using Configuration.DomainService.Tests.ApiVerification;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Configuration.DomainService.Tests.Captcha;

/// <summary>
/// blocks-os#653: the reCAPTCHA v3 settings service against Genesis's real key/value store and MongoDB, with the
/// secret store faked. First save and defaults (H1, H2), every check of §6.3 in order with nothing written (C1 to C3),
/// the secret table (H4, H5), a failed write (C12), delete (H14), two rows, damaged rows (C7), a failed read (C8),
/// the rules (H7, C5), audit and logs (C10), environment separation (C18) and the read budget (P1).
/// </summary>
[Collection(MongoIntegrationCollection.Name)]
public sealed class CaptchaV3ConfigServiceTests : IDisposable
{
    private const string SecretValue = "v3-secret-value-never-shown";

    private readonly MongoIntegrationFixture _fixture;
    private readonly SplitDatabaseContextProvider _db;
    private readonly MongoKeyValueStore _keyValues;
    private readonly List<string> _secretCalls = [];
    private readonly FakeSecrets _secrets;
    private readonly FakeRuleStore _rules = new();
    private readonly Mock<ISecretAuditService> _audit = new();
    private readonly Mock<ISecretAuthorizationService> _authorization = new();
    private readonly List<(string Action, string? Name, string? SecretId)> _auditLog = [];
    private readonly RecordingLogger<CaptchaV3ConfigService> _logger = new();
    private readonly CountingV3Store _store;

    public CaptchaV3ConfigServiceTests(MongoIntegrationFixture fixture)
    {
        _fixture = fixture;
        _db = new SplitDatabaseContextProvider(fixture.Client, fixture.Database, "captcha_v3_" + Guid.NewGuid().ToString("N")[..10]);
        _keyValues = new MongoKeyValueStore(_db, BlocksSecret());
        _store = new CountingV3Store(new CaptchaV3Store(_keyValues, _db));
        _secrets = new FakeSecrets(_secretCalls);
        _authorization.Setup(a => a.ResolveContext()).Returns(new SecretCallerContext { TenantId = "t-1", UserId = "user-1", OrganizationId = "default", Roles = [], IsRoot = false, Impersonated = false });
        _audit
            .Setup(a => a.RecordAsync(It.IsAny<SecretCallerContext>(), It.IsAny<string>(), It.IsAny<Secret?>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<SecretCallerContext, string, Secret?, string, string?, int?, string?, CancellationToken>(
                (_, action, secret, _, _, _, secretId, _) => _auditLog.Add((action, secret?.Name, secretId)))
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => _db.Drop();

    private static IBlocksSecret BlocksSecret()
    {
        var secret = new Mock<IBlocksSecret>();
        secret.SetupGet(s => s.DatabaseConnectionString).Returns(MongoIntegrationFixture.ConnectionString);
        return secret.Object;
    }

    private CaptchaUsability Usability() => new(_keyValues, _db, _secrets, new RecordingLogger<CaptchaUsability>(), _store);

    private CaptchaV3ConfigService Service(ICaptchaV3Store? store = null) =>
        new(store ?? _store, _secrets, _audit.Object, _authorization.Object, _rules, new CaptchaApiRuleGuard(_rules, Usability()), _logger);

    private IMongoCollection<BsonDocument> Rows() => _db.GetCollection<BsonDocument>(CaptchaV3Store.CollectionName);

    private async Task<List<BsonDocument>> V3RowsAsync() =>
        await Rows().Find(new BsonDocument("Key", "captcha-v3")).SortBy(d => d["_id"]).ToListAsync();

    private Task InsertRowAsync(string itemId, BsonValue value) =>
        Rows().InsertOneAsync(new BsonDocument { { "_id", itemId }, { "Key", "captcha-v3" }, { "Value", value } });

    private static BsonDocument Value(bool isEnable, string siteKey, string? secretId, BsonValue? threshold = null) => new()
    {
        { "IsEnable", isEnable },
        { "CaptchaKey", siteKey },
        { "SecretId", (BsonValue?)secretId ?? BsonNull.Value },
        { "Threshold", threshold ?? 0.5 },
    };

    private static SaveCaptchaV3ConfigRequest Request(bool isEnable = false, string? siteKey = "site-key", double? threshold = null, string? secret = null) =>
        new() { IsEnable = isEnable, CaptchaKey = siteKey, Threshold = threshold, CaptchaSecret = secret };

    private Task AddUsableTodayAsync() =>
        _keyValues.AddAsync("captcha", new CaptchaConfigResult { IsEnable = true, Provider = "recaptcha", CaptchaKey = "v2-site", SecretId = _secrets.Add("v2") });

    // ---- first save, defaults and the stored form ----

    [Fact]
    public async Task The_first_save_stores_the_settings_switched_off_with_a_new_secret_and_threshold_0_5()
    {
        var outcome = await Service().SaveAsync(Request(siteKey: "  site-key  ", secret: SecretValue));

        outcome.IsOk.Should().BeTrue();
        var result = outcome.Value!;
        result.IsEnable.Should().BeFalse();
        result.CaptchaKey.Should().Be("site-key");
        result.Threshold.Should().Be(0.5);
        result.SecretStatus.Should().Be(LinkedSecretStatus.Active);
        result.IsUsable.Should().BeTrue();
        JsonSerializer.Serialize(result).Should().NotContain(SecretValue);

        var set = _secrets.SetRequests.Should().ContainSingle().Subject;
        (set.Name, set.Type, set.Value).Should().Be(("captcha-v3", SecretTypes.Service, SecretValue));

        var row = (await V3RowsAsync()).Should().ContainSingle().Subject;
        var value = row["Value"].AsBsonDocument;
        value["IsEnable"].AsBoolean.Should().BeFalse();
        value["CaptchaKey"].AsString.Should().Be("site-key");
        value["SecretId"].AsString.Should().Be(result.SecretId);
        value["Threshold"].BsonType.Should().Be(BsonType.Double);
        value["Threshold"].AsDouble.Should().Be(0.5);
        value.Names.Should().BeEquivalentTo("IsEnable", "CaptchaKey", "SecretId", "Threshold");
        _auditLog.Should().Equal((SecretAuditActions.ConfigSet, "captcha-v3", result.SecretId));
    }

    [Fact]
    public async Task Get_answers_null_when_nothing_is_saved_and_the_settings_otherwise()
    {
        (await Service().GetAsync()).Should().BeNull();

        _rules.With("os.secret.set", captcha: true).With("os.secret.rotate", captcha: true);
        await Service().SaveAsync(Request(secret: SecretValue, threshold: 0.7));
        var result = await Service().GetAsync();

        result!.Threshold.Should().Be(0.7);
        result.CaptchaRuleCount.Should().Be(2);
        result.IsUsable.Should().BeTrue();
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    public async Task The_threshold_bounds_are_accepted(double threshold)
    {
        var outcome = await Service().SaveAsync(Request(threshold: threshold, secret: SecretValue));

        outcome.IsOk.Should().BeTrue();
        outcome.Value!.Threshold.Should().Be(threshold);
    }

    // ---- the checks of §6.3, in order, with nothing written ----

    [Theory]
    [InlineData(1.01, false)]
    [InlineData(-0.01, false)]
    [InlineData(1.01, true)]
    [InlineData(double.NaN, false)]
    public async Task A_threshold_out_of_range_is_refused_on_or_off_and_nothing_is_written(double threshold, bool isEnable)
    {
        var outcome = await Service().SaveAsync(Request(isEnable: isEnable, siteKey: "", threshold: threshold, secret: SecretValue));

        (outcome.Status, outcome.ErrorCode).Should().Be((OutcomeStatus.BadRequest, "captcha_v3_threshold_invalid"));
        (await V3RowsAsync()).Should().BeEmpty();
        _secrets.SetRequests.Should().BeEmpty();
        _auditLog.Should().BeEmpty();
    }

    [Fact]
    public async Task Switching_on_without_a_site_key_is_refused_before_the_secret_check()
    {
        var outcome = await Service().SaveAsync(Request(isEnable: true, siteKey: "  "));

        (outcome.Status, outcome.ErrorCode).Should().Be((OutcomeStatus.BadRequest, "captcha_v3_site_key_required"));
        (await V3RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Switching_on_without_a_secret_is_refused_and_nothing_is_written()
    {
        var outcome = await Service().SaveAsync(Request(isEnable: true));

        (outcome.Status, outcome.ErrorCode).Should().Be((OutcomeStatus.BadRequest, "captcha_v3_secret_required"));
        (await V3RowsAsync()).Should().BeEmpty();
        _secrets.SetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Switching_on_with_a_site_key_and_an_active_secret_saves_it_on()
    {
        await Service().SaveAsync(Request(secret: SecretValue));

        var outcome = await Service().SaveAsync(Request(isEnable: true));

        outcome.Value!.IsEnable.Should().BeTrue();
        outcome.Value.IsUsable.Should().BeTrue();
        (await V3RowsAsync()).Single()["Value"]["IsEnable"].AsBoolean.Should().BeTrue();
    }

    // ---- the linked secret ----

    [Fact]
    public async Task An_edit_without_a_secret_keeps_the_secret_its_id_and_the_stored_threshold()
    {
        var first = (await Service().SaveAsync(Request(secret: SecretValue, threshold: 0.3))).Value!;
        _secretCalls.Clear();

        var edited = (await Service().SaveAsync(Request(siteKey: "other-site", secret: ""))).Value!;

        edited.SecretId.Should().Be(first.SecretId);
        edited.Threshold.Should().Be(0.3);
        edited.CaptchaKey.Should().Be("other-site");
        _secretCalls.Should().NotContain(["secret.Set", "secret.Rotate"]);
        _auditLog.Last().Action.Should().Be(SecretAuditActions.ConfigUpdate);
    }

    [Fact]
    public async Task A_new_value_for_an_active_secret_rotates_it()
    {
        var first = (await Service().SaveAsync(Request(secret: SecretValue))).Value!;

        var edited = (await Service().SaveAsync(Request(isEnable: true, secret: "rotated"))).Value!;

        edited.SecretId.Should().Be(first.SecretId);
        _secrets.Items[first.SecretId!].Value.Should().Be("rotated");
        _secrets.SetRequests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(SecretStatuses.Deleted)]
    [InlineData(null)]
    public async Task A_new_value_for_an_archived_or_missing_secret_creates_and_links_a_new_one(string? status)
    {
        var first = (await Service().SaveAsync(Request(secret: SecretValue))).Value!;
        if (status is null) _secrets.Items.TryRemove(first.SecretId!, out _);
        else _secrets.Items[first.SecretId!] = (status, SecretValue);
        (await Service().GetAsync())!.IsUsable.Should().BeFalse();

        var repaired = (await Service().SaveAsync(Request(isEnable: true, secret: "new-value"))).Value!;

        repaired.SecretId.Should().NotBe(first.SecretId);
        repaired.SecretStatus.Should().Be(LinkedSecretStatus.Active);
        repaired.IsUsable.Should().BeTrue();
        (await Service().GetAsync())!.SecretId.Should().Be(repaired.SecretId);
    }

    [Theory]
    [InlineData(SecretStatuses.Deleted, null)]
    [InlineData(SecretStatuses.Locked, null)]
    [InlineData(SecretStatuses.Locked, "new-value")]
    public async Task Without_an_active_secret_after_the_save_v3_cannot_be_switched_on(string status, string? newValue)
    {
        var first = (await Service().SaveAsync(Request(secret: SecretValue))).Value!;
        _secrets.Items[first.SecretId!] = (status, SecretValue);
        _secretCalls.Clear();

        var outcome = await Service().SaveAsync(Request(isEnable: true, secret: newValue));

        outcome.ErrorCode.Should().Be("captcha_v3_secret_required");
        _secretCalls.Should().NotContain(["secret.Set", "secret.Rotate"]);
        (await V3RowsAsync()).Single()["Value"]["IsEnable"].AsBoolean.Should().BeFalse();
    }

    [Fact]
    public async Task A_locked_secret_gets_a_new_value_as_today_while_v3_stays_off()
    {
        var first = (await Service().SaveAsync(Request(secret: SecretValue))).Value!;
        _secrets.Items[first.SecretId!] = (SecretStatuses.Locked, SecretValue);

        var outcome = await Service().SaveAsync(Request(secret: "new-value"));

        outcome.IsOk.Should().BeTrue();
        _secretCalls.Should().Contain("secret.Rotate");
        outcome.Value!.SecretStatus.Should().Be(LinkedSecretStatus.Locked);
    }

    [Fact]
    public async Task When_the_settings_cannot_be_written_the_new_secret_is_archived_again_and_the_save_fails()
    {
        var failing = new CountingV3Store(new CaptchaV3Store(_keyValues, _db)) { FailWrites = true };

        var act = () => Service(failing).SaveAsync(Request(secret: SecretValue));

        await act.Should().ThrowAsync<InvalidOperationException>();
        var created = _secrets.SetRequests.Should().ContainSingle().Subject;
        _secrets.Deleted.Should().ContainSingle();
        _auditLog.Should().BeEmpty();
        created.Value.Should().Be(SecretValue);
    }

    // ---- delete ----

    [Fact]
    public async Task Delete_archives_each_linked_secret_then_removes_every_row()
    {
        var first = _secrets.Add("a");
        var second = _secrets.Add("b");
        await InsertRowAsync("b", Value(false, "k2", second));
        await InsertRowAsync("a", Value(false, "k1", first));

        await Service().DeleteAsync();

        _secrets.Deleted.Should().BeEquivalentTo([first, second]);
        (await V3RowsAsync()).Should().BeEmpty();
        _auditLog.Should().Equal((SecretAuditActions.ConfigDelete, "captcha-v3", first));
        (await Service().GetAsync()).Should().BeNull();
    }

    [Fact]
    public async Task A_secret_that_is_already_archived_or_purged_does_not_stop_the_delete()
    {
        await InsertRowAsync("a", Value(false, "k", "gone"));
        _secrets.DeleteThrows = new SecretNotFoundException("gone");

        await Service().DeleteAsync();

        (await V3RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_nothing_changes_nothing()
    {
        await Service().DeleteAsync();

        _secretCalls.Should().BeEmpty();
        _auditLog.Should().BeEmpty();
        _rules.Operations.Should().BeEmpty();
    }

    // ---- several rows, damaged rows, a failed read ----

    [Fact]
    public async Task With_two_rows_the_first_by_item_id_counts_for_reading_and_saving()
    {
        await InsertRowAsync("b", Value(true, "second", _secrets.Add("b")));
        await InsertRowAsync("a", Value(false, "first", _secrets.Add("a"), 0.2));

        (await Service().GetAsync())!.CaptchaKey.Should().Be("first");
        await Service().SaveAsync(Request(siteKey: "changed"));

        var rows = await V3RowsAsync();
        rows.Select(r => r["Value"]["CaptchaKey"].AsString).Should().Equal("changed", "second");
    }

    public static TheoryData<BsonValue> DamagedValues() => new()
    {
        BsonNull.Value,
        new BsonString("not a document"),
        new BsonDocument { { "IsEnable", "yes" }, { "CaptchaKey", "k" }, { "SecretId", "s" }, { "Threshold", 0.5 } },
        new BsonDocument { { "IsEnable", false }, { "CaptchaKey", 42 }, { "SecretId", "s" }, { "Threshold", 0.5 } },
        new BsonDocument { { "IsEnable", false }, { "CaptchaKey", "k" }, { "SecretId", true }, { "Threshold", 0.5 } },
        new BsonDocument { { "IsEnable", false }, { "CaptchaKey", "k" }, { "SecretId", "s" }, { "Threshold", "high" } },
    };

    [Theory]
    [MemberData(nameof(DamagedValues))]
    public async Task A_damaged_row_counts_as_on_and_not_usable_and_a_valid_save_repairs_it(BsonValue value)
    {
        await InsertRowAsync("a", value);

        var read = await Service().GetAsync();
        read!.IsEnable.Should().BeTrue();
        read.IsUsable.Should().BeFalse();
        (await Usability().IsConfiguredAsync(CancellationToken.None)).Should().BeFalse();

        var repaired = await Service().SaveAsync(Request(isEnable: true, secret: SecretValue));

        repaired.IsOk.Should().BeTrue();
        var row = (await V3RowsAsync()).Should().ContainSingle().Subject;
        row["_id"].AsString.Should().Be("a");
        CaptchaV3Settings.Of(row).Should().Match<CaptchaV3Settings>(s => !s.IsDamaged && s.IsEnable && s.IsComplete);
        (await Usability().IsConfiguredAsync(CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public async Task A_row_that_is_readable_in_part_keeps_the_fields_that_can_be_read()
    {
        await InsertRowAsync("a", new BsonDocument { { "IsEnable", false }, { "CaptchaKey", "k" }, { "SecretId", BsonNull.Value }, { "Threshold", "high" } });

        var read = await Service().GetAsync();

        (read!.IsEnable, read.CaptchaKey, read.Threshold, read.SecretStatus).Should().Be((true, "k", (double?)null, LinkedSecretStatus.None));
    }

    [Fact]
    public async Task A_failed_read_fails_the_request_and_never_answers_as_if_v3_were_off()
    {
        var failing = new CountingV3Store(new CaptchaV3Store(_keyValues, _db)) { FailReads = true };

        await FluentActions.Awaiting(() => Service(failing).GetAsync()).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => Service(failing).SaveAsync(Request())).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => Service(failing).DeleteAsync()).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => new CaptchaUsability(_keyValues, _db, _secrets, new RecordingLogger<CaptchaUsability>(), failing)
            .IsConfiguredAsync(CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
    }

    // ---- while rules need captcha (§6.5) ----

    [Fact]
    public async Task Switching_off_or_deleting_is_refused_with_the_count_while_rules_need_captcha_and_today_is_not_usable()
    {
        await Service().SaveAsync(Request(secret: SecretValue));
        await Service().SaveAsync(Request(isEnable: true));
        _rules.With("os.secret.set", captcha: true).With("os.secret.rotate", captcha: true).With("os.mail.send", captcha: true);
        _secretCalls.Clear();

        var off = await FluentActions.Awaiting(() => Service().SaveAsync(Request(isEnable: false))).Should().ThrowAsync<CaptchaRequiredByApiRulesException>();
        var delete = await FluentActions.Awaiting(() => Service().DeleteAsync()).Should().ThrowAsync<CaptchaRequiredByApiRulesException>();

        off.Which.Count.Should().Be(3);
        delete.Which.Count.Should().Be(3);
        (await Service().GetAsync())!.IsEnable.Should().BeTrue();
        _secretCalls.Should().NotContain(["secret.Set", "secret.Rotate", "secret.Delete"]);
    }

    [Fact]
    public async Task With_a_usable_configuration_of_today_v3_can_be_switched_off_and_deleted()
    {
        await AddUsableTodayAsync();
        await Service().SaveAsync(Request(secret: SecretValue));
        await Service().SaveAsync(Request(isEnable: true));
        _rules.With("os.secret.set", captcha: true);

        (await Service().SaveAsync(Request(isEnable: false))).IsOk.Should().BeTrue();
        await Service().SaveAsync(Request(isEnable: true));
        await Service().DeleteAsync();

        (await V3RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Switching_on_editing_while_on_and_deleting_settings_that_are_off_are_always_allowed()
    {
        _rules.With("os.secret.set", captcha: true);

        await Service().SaveAsync(Request(secret: SecretValue));
        (await Service().SaveAsync(Request(isEnable: true))).IsOk.Should().BeTrue();
        (await Service().SaveAsync(Request(isEnable: true, threshold: 0.9))).IsOk.Should().BeTrue();
        await FluentActions.Awaiting(() => Service().SaveAsync(Request(isEnable: false))).Should().ThrowAsync<CaptchaRequiredByApiRulesException>();

        _rules.Rules.Clear();
        await Service().SaveAsync(Request(isEnable: false));
        _rules.With("os.secret.set", captcha: true);
        await Service().DeleteAsync();
        (await V3RowsAsync()).Should().BeEmpty();
    }

    // ---- secrets stay out of answers, logs and audit (C10) ----

    [Fact]
    public async Task No_secret_value_reaches_an_answer_a_log_or_an_audit_row()
    {
        var saved = await Service().SaveAsync(Request(secret: SecretValue));
        _secrets.GetThrows = new InvalidOperationException("store down " + SecretValue);
        var read = await Service().GetAsync();

        read!.SecretStatus.Should().Be(LinkedSecretStatus.Unavailable);
        JsonSerializer.Serialize(saved.Value).Should().NotContain(SecretValue);
        JsonSerializer.Serialize(read).Should().NotContain(SecretValue);
        _logger.Entries.Should().NotBeEmpty().And.OnlyContain(e => !e.Message.Contains(SecretValue) && e.Exception == null);
        _audit.Invocations.SelectMany(i => i.Arguments).OfType<string>().Should().NotContain(SecretValue);
    }

    // ---- environment separation (C18) ----

    [Fact]
    public async Task The_settings_belong_to_the_environment_of_the_context()
    {
        var other = new SplitDatabaseContextProvider(_fixture.Client, _fixture.Database, "captcha_v3_other_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await Service().SaveAsync(Request(secret: SecretValue));
            var otherKeyValues = new MongoKeyValueStore(other, BlocksSecret());
            var otherService = new CaptchaV3ConfigService(new CaptchaV3Store(otherKeyValues, other), _secrets, _audit.Object, _authorization.Object, _rules,
                new CaptchaApiRuleGuard(_rules, new CaptchaUsability(otherKeyValues, other, _secrets, new RecordingLogger<CaptchaUsability>())), _logger);

            (await otherService.GetAsync()).Should().BeNull();
            (await Service().GetAsync()).Should().NotBeNull();
        }
        finally
        {
            other.Drop();
        }
    }

    // ---- read budget (P1) ----

    [Fact]
    public async Task Reading_the_settings_costs_two_database_reads_and_one_secret_status_read()
    {
        await Service().SaveAsync(Request(secret: SecretValue));
        _store.Reads = 0;
        _rules.Operations.Clear();
        _secretCalls.Clear();

        await Service().GetAsync();

        (_store.Reads + _rules.Operations.Count).Should().Be(2);
        _secretCalls.Should().Equal("secret.Get");
    }

    /// <summary>Counts reads and can fail them or the writes.</summary>
    internal sealed class CountingV3Store(ICaptchaV3Store inner) : ICaptchaV3Store
    {
        public int Reads { get; set; }
        public bool FailReads { get; init; }
        public bool FailWrites { get; init; }

        public Task<CaptchaV3Rows> ReadAsync(CancellationToken cancellationToken)
        {
            Reads++;
            return FailReads ? throw new InvalidOperationException("read failed") : inner.ReadAsync(cancellationToken);
        }

        public Task<string> AddAsync(CaptchaV3Record record, CancellationToken cancellationToken) =>
            FailWrites ? throw new InvalidOperationException("write failed") : inner.AddAsync(record, cancellationToken);

        public Task<bool> UpdateAsync(string itemId, CaptchaV3Record record, CancellationToken cancellationToken) =>
            FailWrites ? throw new InvalidOperationException("write failed") : inner.UpdateAsync(itemId, record, cancellationToken);

        public Task DeleteAllAsync(CancellationToken cancellationToken) => inner.DeleteAllAsync(cancellationToken);
    }
}
