using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.ApiVerification;
using DataGateway.DomainService.Helpers;
using FluentAssertions;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Configuration.DomainService.Tests.ApiVerification;

/// <summary>With MongoDB: unique index, two saves at once, change records, environment separation, MFA setting (C3, C4, C5, P3).</summary>
[Collection(MongoIntegrationCollection.Name)]
public sealed class ApiVerificationRuleStoreTests : IDisposable
{
    private readonly MongoIntegrationFixture _fixture;
    private readonly SplitDatabaseContextProvider _envA;
    private readonly SplitDatabaseContextProvider _envB;

    public ApiVerificationRuleStoreTests(MongoIntegrationFixture fixture)
    {
        _fixture = fixture;
        _envA = new SplitDatabaseContextProvider(fixture.Client, fixture.Database, "avr_a_" + Guid.NewGuid().ToString("N")[..10]);
        _envB = new SplitDatabaseContextProvider(fixture.Client, fixture.Database, "avr_b_" + Guid.NewGuid().ToString("N")[..10]);
        TestBlocksContext.Set("tenant-a", "admin-1", "org-1");
    }

    public void Dispose()
    {
        TestBlocksContext.Clear();
        _envA.Drop();
        _envB.Drop();
    }

    private static ApiVerificationRule Rule(string name, bool captcha = false, bool mfa = false, string by = "admin-1", int minute = 0) => new()
    {
        ApiName = name,
        ApiNameKey = ApiVerificationRule.KeyOf(name),
        Service = "blocks-os-net-react",
        RequireCaptcha = captcha,
        RequireMfa = mfa,
        LastUpdatedBy = by,
        LastUpdatedDate = new DateTime(2026, 12, 31, 12, minute, 0, DateTimeKind.Utc),
    };

    [Fact]
    public async Task The_first_write_creates_the_unique_index_on_the_name_key()
    {
        await new ApiVerificationRuleStore(_envA).SaveAsync(Rule("os.secret.set", captcha: true), CancellationToken.None);

        var indexes = await (await _envA.GetCollection<BsonDocument>(ApiVerificationRule.CollectionName).Indexes.ListAsync()).ToListAsync();
        var index = indexes.Single(i => i["name"] == ApiVerificationRuleStore.UniqueIndexName);
        index["unique"].AsBoolean.Should().BeTrue();
        index["key"].AsBsonDocument.Names.Should().Equal("ApiNameKey");
    }

    [Fact]
    public async Task Save_replaces_the_rule_and_keeps_its_creation_stamp()
    {
        var store = new ApiVerificationRuleStore(_envA);
        await store.SaveAsync(Rule("os.secret.set", captcha: true, by: "first", minute: 1), CancellationToken.None);
        await store.SaveAsync(Rule("OS.secret.set", mfa: true, by: "second", minute: 2), CancellationToken.None);

        var rule = (await store.ListAsync(CancellationToken.None)).Should().ContainSingle().Subject;
        rule.RequireCaptcha.Should().BeFalse();
        rule.RequireMfa.Should().BeTrue();
        rule.CreatedBy.Should().Be("first");
        rule.CreatedDate.Should().Be(new DateTime(2026, 12, 31, 12, 1, 0, DateTimeKind.Utc));
        rule.LastUpdatedBy.Should().Be("second");
        rule.ApiName.Should().Be("OS.secret.set");
        rule.ItemId.Should().NotBeNullOrEmpty();
        (await store.FindAsync("os.secret.set", CancellationToken.None))!.RequireMfa.Should().BeTrue();
        (await store.CountCaptchaRulesAsync(CancellationToken.None)).Should().Be(0);
    }

    [Fact]
    public async Task Saves_that_meet_leave_exactly_one_rule()
    {
        ApiVerificationRuleStore.ResetIndexCache();
        var saves = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
            new ApiVerificationRuleStore(_envA).SaveAsync(Rule("os.mail.send", captcha: i % 2 == 0, mfa: i % 2 == 1, minute: i), CancellationToken.None)));

        await Task.WhenAll(saves);

        (await new ApiVerificationRuleStore(_envA).ListAsync(CancellationToken.None)).Should().ContainSingle();
    }

    [Fact]
    public async Task Rules_and_records_stay_in_the_environment_of_the_context()
    {
        await new ApiVerificationRuleStore(_envA).SaveAsync(Rule("os.secret.set", captcha: true), CancellationToken.None);
        await new ApiVerificationRuleStore(_envA).AddChangeRecordAsync(new BsonDocument("_id", "r1"), CancellationToken.None);

        (await new ApiVerificationRuleStore(_envB).ListAsync(CancellationToken.None)).Should().BeEmpty();
        (await new ApiVerificationRuleStore(_envB).CountCaptchaRulesAsync(CancellationToken.None)).Should().Be(0);
        (await new ApiVerificationRuleStore(_envA).CountCaptchaRulesAsync(CancellationToken.None)).Should().Be(1);
        (await _envB.GetCollection<BsonDocument>(AuditLogDocument.CollectionName).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);
    }

    [Fact]
    public async Task Change_records_are_added_and_removed_by_id_and_rules_deleted_by_key()
    {
        var store = new ApiVerificationRuleStore(_envA);
        var id = await store.AddChangeRecordAsync(new BsonDocument { { "_id", "rec-1" }, { "Action", "x" } }, CancellationToken.None);
        id.Should().Be("rec-1");
        await store.RemoveChangeRecordAsync("rec-1", CancellationToken.None);
        (await _envA.GetCollection<BsonDocument>(AuditLogDocument.CollectionName).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)).Should().Be(0);

        await store.SaveAsync(Rule("os.secret.set", captcha: true), CancellationToken.None);
        await store.DeleteAsync("os.secret.set", CancellationToken.None);
        (await store.ListAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_service_with_mongo_records_every_save_and_delete_of_two_admins()
    {
        var catalog = new FakeCatalog().With("os.secret.set");
        var store = new ApiVerificationRuleStore(_envA);
        var service = new ApiVerificationService(catalog, store, new FakeCaptchaUsability(), new FakeMfaAvailability(), TimeProvider.System);

        await service.SaveAsync(new SaveApiVerificationRuleRequest { ApiName = "os.secret.set", RequireCaptcha = true }, CancellationToken.None);
        TestBlocksContext.Set("tenant-a", "admin-2", "org-1");
        await service.SaveAsync(new SaveApiVerificationRuleRequest { ApiName = "os.secret.set", RequireMfa = true }, CancellationToken.None);
        await service.DeleteAsync(new DeleteApiVerificationRuleRequest { ApiName = "os.secret.set" }, CancellationToken.None);

        var records = await _envA.GetCollection<BsonDocument>(AuditLogDocument.CollectionName).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        records.Select(r => r["Action"].AsString).Should().BeEquivalentTo(
            ["api-verification-rule-save", "api-verification-rule-save", "api-verification-rule-delete"]);
        records.Select(r => r["UserId"].AsString).Should().BeEquivalentTo(["admin-1", "admin-2", "admin-2"]);
        records.Should().OnlyContain(r => r["ResourceId"].AsString == "api-verification-rule:os.secret.set");
        (await store.ListAsync(CancellationToken.None)).Should().BeEmpty();
    }

    // ---- MFA setting (spec §6.6) ----

    private MfaAvailability Mfa(MfaConfiguration? stored)
    {
        var kv = new Mock<IKeyValueStore>();
        kv.Setup(s => s.GetAsync<MfaConfiguration>("mfa-config", true, It.IsAny<CancellationToken>())).ReturnsAsync(stored);
        return new MfaAvailability(kv.Object, _envA);
    }

    [Theory]
    [InlineData(true, new[] { UserMfaType.Email }, true)]
    [InlineData(true, new[] { UserMfaType.TOTP }, true)]
    [InlineData(true, new[] { UserMfaType.Sms }, false)]
    [InlineData(false, new[] { UserMfaType.Email }, false)]
    [InlineData(true, new UserMfaType[0], false)]
    public async Task Mfa_is_enabled_when_on_with_email_or_authenticator_codes(bool enabled, UserMfaType[] types, bool expected)
    {
        (await Mfa(new MfaConfiguration { EnableMfa = enabled, UserMfaTypes = [.. types] }).IsEnabledAsync(CancellationToken.None)).Should().Be(expected);
    }

    [Fact]
    public async Task Without_the_key_the_older_default_document_counts_and_neither_means_off()
    {
        (await Mfa(null).IsEnabledAsync(CancellationToken.None)).Should().BeFalse();

        await _envA.GetCollection<MfaConfiguration>("MfaConfigurations").InsertOneAsync(
            new MfaConfiguration { ItemId = Guid.NewGuid().ToString("N"), Name = "Default", EnableMfa = true, UserMfaTypes = [UserMfaType.Email] });

        (await Mfa(null).IsEnabledAsync(CancellationToken.None)).Should().BeTrue();
        MfaAvailability.IsEnabled(null).Should().BeFalse();
    }
}
