using Blocks.Genesis;
using Configuration.DomainService.ApiVerification;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using MongoDB.Bson;

namespace Configuration.DomainService.Tests.ApiVerification;

/// <summary>Spec §6.2: reading the catalog (C15).</summary>
[Collection(MongoIntegrationCollection.Name)]
public sealed class ApiVerificationCatalogTests(MongoIntegrationFixture fixture)
{
    private static ApiVerificationCatalogDocumentEntry Entry(string? name, string? service = "blocks-os-net-react", bool? captcha = true, bool? mfa = true, bool? isPublic = null) =>
        new() { Name = name, Service = service, SupportsCaptcha = captcha, SupportsMfa = mfa, IsPublic = isPublic };

    [Fact]
    public void Entries_without_a_name_a_service_or_any_check_are_left_out_with_a_warning()
    {
        var logger = new RecordingLogger<ApiVerificationCatalog>();

        var entries = ApiVerificationCatalog.Normalize(
            [Entry("os.secret.set"), Entry(" "), Entry("os.a", service: null), Entry("os.b", captcha: false, mfa: null), null], logger);

        entries.Select(e => e.Name).Should().Equal("os.secret.set");
        logger.Entries.Where(e => e.Level == LogLevel.Warning).Should().HaveCount(4);
    }

    [Fact]
    public void A_repeated_name_ignoring_case_keeps_the_first_entry_with_a_warning()
    {
        var logger = new RecordingLogger<ApiVerificationCatalog>();

        var entries = ApiVerificationCatalog.Normalize([Entry("os.secret.set", mfa: false), Entry(" OS.SECRET.SET ", captcha: false)], logger);

        entries.Should().ContainSingle().Which.Should().Be(new ApiVerificationCatalogEntry("os.secret.set", "blocks-os-net-react", true, false, false));
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("first entry counts"));
    }

    [Fact]
    public void Missing_flags_count_as_false_and_a_public_entry_never_supports_mfa()
    {
        var entries = ApiVerificationCatalog.Normalize(
            [Entry("os.public.signup", captcha: true, mfa: true, isPublic: true), Entry("os.only-mfa", captcha: null, mfa: true)],
            new RecordingLogger<ApiVerificationCatalog>());

        entries[0].Should().Be(new ApiVerificationCatalogEntry("os.public.signup", "blocks-os-net-react", true, false, true));
        entries[1].Should().Be(new ApiVerificationCatalogEntry("os.only-mfa", "blocks-os-net-react", false, true, false));
        entries[0].Key.Should().Be("os.public.signup");
    }

    [Fact]
    public async Task A_missing_key_is_an_empty_catalog()
    {
        var store = new Mock<IKeyValueStore>();
        store.Setup(s => s.GetAsync<ApiVerificationCatalogDocument>(ApiVerificationCatalog.Key, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ApiVerificationCatalogDocument?)null);

        var entries = await new ApiVerificationCatalog(store.Object, new RecordingLogger<ApiVerificationCatalog>()).GetAsync(CancellationToken.None);

        entries.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_read_is_an_error_not_an_empty_catalog()
    {
        var store = new Mock<IKeyValueStore>();
        store.Setup(s => s.GetAsync<ApiVerificationCatalogDocument>(ApiVerificationCatalog.Key, false, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("root database"));

        var act = () => new ApiVerificationCatalog(store.Object, new RecordingLogger<ApiVerificationCatalog>()).GetAsync(CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task Reads_the_root_document_in_the_form_a_person_adds_it()
    {
        var secret = new Mock<IBlocksSecret>();
        secret.SetupGet(s => s.DatabaseConnectionString).Returns(MongoIntegrationFixture.ConnectionString);
        secret.SetupGet(s => s.RootDatabaseName).Returns("catalog_root_" + Guid.NewGuid().ToString("N")[..8]);
        var store = new MongoKeyValueStore(fixture.DbContextProvider, secret.Object);
        var value = new BsonDocument("apis", new BsonArray
        {
            new BsonDocument { { "name", "os.secret.get-value" }, { "service", "blocks-os-net-react" }, { "supportsCaptcha", true }, { "supportsMfa", true }, { "isPublic", false } },
            new BsonDocument { { "name", "iam.user.deactivate" }, { "service", "blocks-iam" }, { "supportsMfa", true }, { "note", "extra fields are ignored" } },
        });
        await store.SetAsync(ApiVerificationCatalog.Key, value, impersonated: false);

        var entries = await new ApiVerificationCatalog(store, new RecordingLogger<ApiVerificationCatalog>()).GetAsync(CancellationToken.None);

        entries.Should().Equal(
            new ApiVerificationCatalogEntry("os.secret.get-value", "blocks-os-net-react", true, true, false),
            new ApiVerificationCatalogEntry("iam.user.deactivate", "blocks-iam", false, true, false));
    }
}
