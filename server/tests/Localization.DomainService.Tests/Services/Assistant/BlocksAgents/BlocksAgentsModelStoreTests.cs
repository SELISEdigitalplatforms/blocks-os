using Blocks.Genesis;
using Blocks.Secrets;
using FluentAssertions;
using Localization.DomainService.Services;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;
using static Localization.DomainService.Tests.Services.Assistant.BlocksAgents.BlocksAgentsFixture;

namespace Localization.DomainService.Tests.Services.Assistant.BlocksAgents
{
    /// <summary>
    /// Spec #374 §6.2 and §6.3 against local MongoDB (EphemeralMongo through Blocks.TestSupport): the catalogue read by
    /// <c>_id</c> in the catalogue tenant with Studio's base64 rule (H4, ported <c>LLMModelConfigRepositoryTests</c>), and
    /// the key lookup on the deployment connection: project record first, the catalogue tenant's next, the inline key
    /// last, and the unusable-record and store failures (H5, C5, C6, C7).
    /// </summary>
    public sealed class BlocksAgentsModelStoreTests : IDisposable
    {
        private const string DeploymentConnection = "deployment-connection";
        private const string Project = "project-p";
        private static readonly string _recordName = $"blocks-agents.model.{ModelId}.api-key";

        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec374_" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly FakeVault _vault = new();
        private readonly ServiceProvider _services;

        public BlocksAgentsModelStoreTests()
        {
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(p => p.GetDatabase(DeploymentConnection, SecretCollections.DatabaseName, It.IsAny<bool>())).Returns(_database);
            _provider.Setup(p => p.GetCollection<BlocksAgentModel>(It.IsAny<string>(), BlocksAgentsModelCatalog.CollectionName))
                .Returns((string tenant, string name) => _database.GetCollection<BlocksAgentModel>(tenant + "_" + name));

            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns(DeploymentConnection);
            _services = new ServiceCollection()
                .AddSingleton(_provider.Object)
                .AddSingleton(secret.Object)
                .AddSingleton<ISecretValueStore>(_vault)
                .BuildServiceProvider();
        }

        public void Dispose()
        {
            _services.Dispose();
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private sealed class FakeVault : ISecretValueStore
        {
            public Dictionary<string, string?> Values { get; } = new();
            public Exception? Throw { get; set; }
            public List<string> Reads { get; } = new();

            public Task<string?> GetAsync(string secretId, CancellationToken cancellationToken = default)
            {
                Reads.Add(secretId);
                if (Throw != null) throw Throw;
                return Task.FromResult(Values.GetValueOrDefault(secretId));
            }

            public Task SetAsync(string secretId, string value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task DeleteAsync(string secretId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task PurgeAsync(string secretId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }

        private IMongoCollection<BsonDocument> Secrets => _database.GetCollection<BsonDocument>(SecretCollections.Secrets);

        private async Task Record(string id, string tenant, string status = "active", string type = "service", string? value = "value-of-",
            int ageDays = 0, string? name = null)
        {
            await Secrets.InsertOneAsync(new BsonDocument
            {
                ["_id"] = id,
                ["TenantId"] = tenant,
                ["Name"] = name ?? _recordName,
                ["NameLower"] = (name ?? _recordName).ToLowerInvariant(),
                ["Status"] = status,
                ["Type"] = type,
                ["LastUpdatedDate"] = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-ageDays)
            });
            if (value != null) _vault.Values[id] = value.Length == 0 ? "" : value + id;
        }

        private BlocksAgentsModelKeyStore KeyStore() => new(_services);

        private Task<ModelKeyLookup> Find(string project = Project, string inlineKey = "") =>
            KeyStore().FindKeyAsync(ModelId, project, CatalogTenant, inlineKey, CancellationToken.None);

        // ---- catalogue (H4) ----

        [Fact]
        public async Task The_catalogue_reads_the_entry_by_id_from_the_catalogue_tenants_collection_and_decodes_it()
        {
            var tenantCollection = _database.GetCollection<BsonDocument>(CatalogTenant + "_" + BlocksAgentsModelCatalog.CollectionName);
            await tenantCollection.InsertManyAsync(new[]
            {
                new BsonDocument
                {
                    ["_id"] = ModelId, ["Provider"] = "azure", ["ModelName"] = ModelName, ["ModelType"] = "chat",
                    ["ApiBase"] = Base64(ApiBase), ["ApiKey"] = Base64("inline-key"), ["ApiVersion"] = ApiVersion,
                    ["IsDefault"] = false, ["is_hidden_from_ui"] = true, ["CustomParameters"] = new BsonDocument("x", 1)
                },
                new BsonDocument { ["_id"] = "other", ["Provider"] = "openai", ["ModelName"] = "other", ["ApiBase"] = "", ["ApiKey"] = "" }
            });
            await _database.GetCollection<BsonDocument>("other-tenant_" + BlocksAgentsModelCatalog.CollectionName)
                .InsertOneAsync(new BsonDocument { ["_id"] = ModelId, ["Provider"] = "openai", ["ModelName"] = "wrong" });
            var catalog = new BlocksAgentsModelCatalog(_services);

            var entry = await catalog.FindAsync(CatalogTenant, ModelId, CancellationToken.None);

            entry.Should().NotBeNull();
            entry!.Id.Should().Be(ModelId);
            entry.Provider.Should().Be("azure");
            entry.ModelName.Should().Be(ModelName);
            entry.ApiBase.Should().Be(ApiBase);
            entry.ApiKeyInline.Should().Be("inline-key");
            entry.ApiVersion.Should().Be(ApiVersion);
            (await catalog.FindAsync(CatalogTenant, "missing", CancellationToken.None)).Should().BeNull();
        }

        [Fact]
        public async Task Spec375_H1_C8_names_are_read_for_several_ids_in_one_query_without_endpoint_or_key()
        {
            var tenantCollection = _database.GetCollection<BsonDocument>(CatalogTenant + "_" + BlocksAgentsModelCatalog.CollectionName);
            await tenantCollection.InsertManyAsync(new[]
            {
                new BsonDocument
                {
                    ["_id"] = ModelId, ["Provider"] = "azure", ["ModelName"] = ModelName, ["ModelNameLabel"] = "GPT-4o Mini",
                    ["ApiBase"] = Base64(ApiBase), ["ApiKey"] = Base64("inline-key"), ["ApiVersion"] = ApiVersion
                },
                new BsonDocument { ["_id"] = "second", ["Provider"] = "openai", ["ModelName"] = "gpt-4.1", ["ApiBase"] = "https://api.openai.com/v1", ["ApiKey"] = "k" },
                new BsonDocument { ["_id"] = "not-asked", ["Provider"] = "openai", ["ModelName"] = "other" }
            });
            var catalog = new BlocksAgentsModelCatalog(_services);

            var entries = await catalog.FindNamesAsync(CatalogTenant, new[] { "second", ModelId, "missing" }, CancellationToken.None);

            entries.Select(e => e.Id).Should().BeEquivalentTo("second", ModelId);
            var mini = entries.Single(e => e.Id == ModelId);
            mini.ModelName.Should().Be(ModelName);
            mini.ModelNameLabel.Should().Be("GPT-4o Mini");
            entries.Should().OnlyContain(e => e.ApiBase == "" && e.ApiKeyInline == "" && e.ApiVersion == null && e.Provider == "");
        }

        [Fact]
        public async Task The_catalogue_never_writes()
        {
            var catalog = new BlocksAgentsModelCatalog(_services);

            await catalog.FindAsync(CatalogTenant, ModelId, CancellationToken.None);

            (await _database.ListCollectionNames().ToListAsync()).Should().BeEmpty();
        }

        [Theory]
        [InlineData("https://api.example.test", "https://api.example.test")]
        [InlineData("", "")]
        [InlineData(null, "")]
        [InlineData("not base64!", "not base64!")]
        [InlineData("sk-plain-key", "sk-plain-key")]
        public void H4_a_value_that_is_not_base64_is_left_unchanged(string? stored, string expected)
        {
            BlocksAgentsModelCatalog.DecodeBase64IfNeeded(stored).Should().Be(expected);
        }

        [Fact]
        public void H4_base64_is_decoded_as_utf8()
        {
            BlocksAgentsModelCatalog.DecodeBase64IfNeeded(Base64("https://x.openai.azure.com/")).Should().Be("https://x.openai.azure.com/");
            BlocksAgentsModelCatalog.DecodeBase64IfNeeded(Base64("sk-é-key")).Should().Be("sk-é-key");
        }

        [Fact]
        public void H4_a_base64_value_that_decodes_to_invalid_utf8_is_left_unchanged()
        {
            // "AAAA" is valid base64 for three zero bytes (valid UTF-8); "/w==" decodes to 0xFF, which is not.
            BlocksAgentsModelCatalog.DecodeBase64IfNeeded("/w==").Should().Be("/w==");
        }

        // ---- key lookup (H5, C5, C6, C7) ----

        [Fact]
        public async Task H5_the_projects_usable_record_is_used_first_from_the_deployment_connection()
        {
            await Record("rec-project", Project);
            await Record("rec-catalog", CatalogTenant);

            var result = await Find();

            result.Cause.Should().BeNull();
            result.Key.Should().Be("value-of-rec-project");
            _provider.Verify(p => p.GetDatabase(DeploymentConnection, SecretCollections.DatabaseName, It.IsAny<bool>()), Times.AtLeastOnce);
            _provider.Verify(p => p.GetDatabase(It.IsAny<string>()), Times.Never);
            _vault.Reads.Should().Equal("rec-project");
        }

        [Fact]
        public async Task H5_without_a_project_record_the_catalogue_tenants_record_is_used()
        {
            await Record("rec-catalog", CatalogTenant);
            await Record("rec-other", "other-project");

            (await Find()).Key.Should().Be("value-of-rec-catalog");
        }

        [Fact]
        public async Task H5_A11_when_the_project_is_the_catalogue_tenant_or_empty_its_own_lookup_is_skipped()
        {
            await Record("rec-catalog", CatalogTenant);

            (await Find(project: CatalogTenant)).Key.Should().Be("value-of-rec-catalog");
            (await Find(project: "")).Key.Should().Be("value-of-rec-catalog");
            _vault.Reads.Should().Equal("rec-catalog", "rec-catalog");
        }

        [Fact]
        public async Task H5_the_newest_record_of_an_owner_decides()
        {
            await Record("rec-a-old", CatalogTenant, status: "locked", ageDays: 3);
            await Record("rec-b-new", CatalogTenant, ageDays: 1);

            (await Find()).Key.Should().Be("value-of-rec-b-new");
        }

        [Fact]
        public async Task H5_records_of_the_same_date_are_ordered_by_id_descending()
        {
            await Record("rec-1", CatalogTenant, status: "locked");
            await Record("rec-2", CatalogTenant);

            (await Find()).Key.Should().Be("value-of-rec-2");
        }

        [Fact]
        public async Task H5_the_record_name_is_compared_in_lower_case()
        {
            await Record("rec-catalog", CatalogTenant, name: _recordName.ToUpperInvariant());

            (await Find()).Key.Should().Be("value-of-rec-catalog");
            BlocksAgentsModelKeyStore.RecordName("ABC-Model").Should().Be("blocks-agents.model.abc-model.api-key");
        }

        [Fact]
        public async Task H5_with_no_record_the_decoded_inline_key_is_used()
        {
            (await Find(inlineKey: "inline-key")).Key.Should().Be("inline-key");
            _vault.Reads.Should().BeEmpty();
        }

        [Fact]
        public async Task C6_with_no_record_and_no_inline_key_it_fails_with_no_key()
        {
            (await Find()).Cause.Should().Be(TranslationModelCauses.NoKey);
        }

        [Fact]
        public async Task C6_a_deleted_project_record_falls_through_to_the_catalogue_tenants_record()
        {
            await Record("rec-project", Project, status: "deleted");
            await Record("rec-catalog", CatalogTenant);

            (await Find()).Key.Should().Be("value-of-rec-catalog");
        }

        [Fact]
        public async Task C6_a_deleted_project_record_without_another_record_uses_the_inline_key()
        {
            await Record("rec-project", Project, status: "deleted");

            (await Find(inlineKey: "inline-key")).Key.Should().Be("inline-key");
        }

        [Theory]
        [InlineData("locked", "service", "value-of-")]
        [InlineData("deleted", "service", "value-of-")]
        [InlineData("active", "api", "value-of-")]
        [InlineData("active", "", "value-of-")]
        [InlineData("active", "service", null)]
        [InlineData("active", "both", "")]
        public async Task C5_an_unusable_deciding_record_fails_and_never_uses_the_inline_key(string status, string type, string? value)
        {
            await Record("rec-catalog", CatalogTenant, status: status, type: type, value: value);

            var result = await Find(inlineKey: "inline-key");

            result.Cause.Should().Be(TranslationModelCauses.KeyRecordUnusable);
            result.Key.Should().BeNull();
        }

        [Fact]
        public async Task C5_a_locked_project_record_fails_without_falling_through()
        {
            await Record("rec-project", Project, status: "locked");
            await Record("rec-catalog", CatalogTenant);

            (await Find()).Cause.Should().Be(TranslationModelCauses.KeyRecordUnusable);
        }

        [Fact]
        public async Task A_both_type_record_is_usable()
        {
            await Record("rec-catalog", CatalogTenant, type: "both");

            (await Find()).Key.Should().Be("value-of-rec-catalog");
        }

        [Fact]
        public async Task C7_a_vault_failure_is_thrown_for_the_resolver_to_report()
        {
            await Record("rec-catalog", CatalogTenant);
            _vault.Throw = new SecretVaultException("vault down", "Get", "rec-catalog", new InvalidOperationException());

            var act = () => Find();

            await act.Should().ThrowAsync<SecretVaultException>();
        }

        [Fact]
        public async Task A_host_without_the_database_or_secret_services_builds_both_stores_and_fails_only_on_use()
        {
            using var empty = new ServiceCollection().BuildServiceProvider();
            var store = new BlocksAgentsModelKeyStore(empty);
            var catalog = new BlocksAgentsModelCatalog(empty);

            var findKey = () => store.FindKeyAsync(ModelId, Project, CatalogTenant, "", CancellationToken.None);
            var findModel = () => catalog.FindAsync(CatalogTenant, ModelId, CancellationToken.None);

            await findKey.Should().ThrowAsync<InvalidOperationException>();
            await findModel.Should().ThrowAsync<InvalidOperationException>();
        }
    }
}
