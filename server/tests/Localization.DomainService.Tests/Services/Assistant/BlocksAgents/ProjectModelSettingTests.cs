using Blocks.TestSupport;
using FluentAssertions;
using Localization.DomainService.Repositories.LocalizationAi;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;
using static Localization.DomainService.Tests.Services.Assistant.BlocksAgents.BlocksAgentsFixture;
using ManualTimeProvider = Localization.DomainService.Tests.Shared.ManualTimeProvider;

namespace Localization.DomainService.Tests.Services.Assistant.BlocksAgents
{
    /// <summary>A settings store that counts its reads and keeps the saves; it can throw or wait for a release.</summary>
    internal sealed class CountingProjectSettings : ILocalizationAiSettingsRepository
    {
        private int _reads;

        public Dictionary<string, LocalizationAiProjectSettings> Documents { get; } = new(StringComparer.Ordinal);
        public Exception? Throw { get; set; }
        public TaskCompletionSource? Release { get; set; }
        public int Reads => Volatile.Read(ref _reads);
        public List<string> ReadProjects { get; } = new();
        public List<(string ProjectId, string? ModelId, string? UpdatedBy, DateTime UpdatedDate)> Saves { get; } = new();

        public void Save(string projectId, string? modelId) =>
            Documents[projectId] = new LocalizationAiProjectSettings { ModelId = modelId };

        public async Task<LocalizationAiProjectSettings?> FindAsync(string projectId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            lock (ReadProjects) ReadProjects.Add(projectId);
            if (Release != null)
                await Release.Task.WaitAsync(cancellationToken);
            if (Throw != null) throw Throw;
            return Documents.GetValueOrDefault(projectId);
        }

        public Task SaveAsync(string projectId, string? modelId, string? updatedBy, DateTime updatedDate, CancellationToken cancellationToken)
        {
            if (Throw != null) throw Throw;
            Saves.Add((projectId, modelId, updatedBy, updatedDate));
            Documents[projectId] = new LocalizationAiProjectSettings
            {
                ModelId = modelId, UpdatedBy = updatedBy, UpdatedDate = updatedDate
            };
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Spec #375 §6.2: the resolver step that reads a project's saved model while model selection is on (H5, H6, H12,
    /// C2, C9, C10, Q1, Q4, Q6).
    /// </summary>
    public class ProjectModelResolverStepTests
    {
        private const string SecondModel = "model-second-2";
        private const string RemovedModel = "model-removed-0";

        private readonly CountingCatalog _catalog = new();
        private readonly CountingKeyStore _keys = new();
        private readonly CountingProjectSettings _projects = new();
        private readonly RecordingLogger<TranslationModelResolver> _logger = new();
        private readonly ManualTimeProvider _clock = new();

        private static IConfiguration Selection(bool enabled = true, string? defaultModelId = ModelId, string[]? allowed = null) =>
            Settings(defaultModelId: defaultModelId, allowed: allowed ?? new[] { ModelId, SecondModel },
                extra: (LocalizationAiSettings.ModelSelectionEnabledKey, enabled ? "true" : "false"));

        private TranslationModelResolver Resolver(IConfiguration settings) => new(settings, _catalog, _keys, _logger, _clock, _projects);

        private List<string> Warnings => _logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();

        [Fact]
        public async Task C2_Q1_while_selection_is_off_no_project_setting_is_read_and_the_default_is_used()
        {
            _projects.Save("p", SecondModel);

            var result = await Resolver(Selection(enabled: false)).ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            result.ModelId.Should().Be(ModelId);
            _projects.Reads.Should().Be(0);
            _catalog.Requests.Should().Equal((CatalogTenant, ModelId));
        }

        [Fact]
        public async Task C15_the_phase_1_constructor_without_a_settings_store_never_reads_one()
        {
            var resolver = new TranslationModelResolver(Selection(), _catalog, _keys, _logger, _clock);

            (await resolver.ResolveAsync("p")).ModelId.Should().Be(ModelId);
            _projects.Reads.Should().Be(0);
        }

        [Fact]
        public async Task H5_an_allowed_saved_model_replaces_the_default()
        {
            _projects.Save("p", SecondModel);

            var result = await Resolver(Selection()).ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            result.ModelId.Should().Be(SecondModel);
            _projects.ReadProjects.Should().Equal("p");
            _catalog.Requests.Should().Equal((CatalogTenant, SecondModel));
            _keys.Requests.Should().ContainSingle().Which.ModelId.Should().Be(SecondModel);
            Warnings.Should().BeEmpty();
        }

        [Fact]
        public async Task H5_an_allowed_saved_model_resolves_even_without_a_default()
        {
            _projects.Save("p", " " + SecondModel + " ");

            var result = await Resolver(Selection(defaultModelId: null)).ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            result.ModelId.Should().Be(SecondModel);
        }

        [Fact]
        public async Task H12_B7_a_saved_model_that_is_no_longer_allowed_uses_the_default_without_a_warning()
        {
            _projects.Save("p", RemovedModel);

            var result = await Resolver(Selection()).ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            result.ModelId.Should().Be(ModelId);
            _catalog.Requests.Should().Equal((CatalogTenant, ModelId));
            Warnings.Should().BeEmpty();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task H4_no_saved_model_uses_the_default(string? saved)
        {
            _projects.Save("p", saved);

            (await Resolver(Selection()).ResolveAsync("p")).ModelId.Should().Be(ModelId);
            _projects.Reads.Should().Be(1);
        }

        [Fact]
        public async Task A_missing_document_uses_the_default()
        {
            (await Resolver(Selection()).ResolveAsync("p")).ModelId.Should().Be(ModelId);
            _projects.Reads.Should().Be(1);
        }

        [Fact]
        public async Task A_call_without_a_project_reads_no_setting()
        {
            (await Resolver(Selection()).ResolveAsync("")).ModelId.Should().Be(ModelId);
            _projects.Reads.Should().Be(0);
        }

        [Fact]
        public async Task The_default_rules_still_apply_after_the_read()
        {
            var noDefault = await Resolver(Selection(defaultModelId: null)).ResolveAsync("p");
            noDefault.Cause.Should().Be(TranslationModelCauses.NoDefaultModel);

            var notAllowed = await Resolver(Selection(defaultModelId: RemovedModel)).ResolveAsync("q");
            notAllowed.Cause.Should().Be(TranslationModelCauses.ModelNotAllowed);
            _catalog.Reads.Should().Be(0);
        }

        [Fact]
        public async Task C9_a_failed_read_is_store_unreachable_with_one_warning_and_is_cached()
        {
            _projects.Throw = new InvalidOperationException("mongodb://secret-host/db unreachable");
            var resolver = Resolver(Selection());

            var result = await resolver.ResolveAsync("p");
            var again = await resolver.ResolveAsync("p");

            result.Succeeded.Should().BeFalse();
            result.Cause.Should().Be(TranslationModelCauses.StoreUnreachable);
            again.Should().BeSameAs(result);
            _projects.Reads.Should().Be(1);
            _catalog.Reads.Should().Be(0);
            Warnings.Should().ContainSingle().Which.Should().Be(
                "Localization AI: Blocks Agents model not resolved for project p (store_unreachable, model none: InvalidOperationException); this project uses the Azure fallback for 5 minutes");
        }

        [Fact]
        public async Task A_read_slower_than_5_s_is_a_timeout()
        {
            _projects.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resolver = Resolver(Selection());

            var pending = resolver.ResolveAsync("p");
            pending.IsCompleted.Should().BeFalse();
            _clock.Advance(TranslationModelResolver.ResolutionTimeout);
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));

            result.Cause.Should().Be(TranslationModelCauses.Timeout);
            result.ModelId.Should().BeNull("the model is not known before the setting is read");
            _catalog.Reads.Should().Be(0);
        }

        [Fact]
        public async Task C10_an_allowed_saved_model_whose_catalogue_entry_is_gone_fails_and_does_not_switch_to_the_default()
        {
            _projects.Save("p", SecondModel);
            _catalog.Entry = null;

            var result = await Resolver(Selection()).ResolveAsync("p");

            result.Succeeded.Should().BeFalse();
            result.Cause.Should().Be(TranslationModelCauses.NoCatalogEntry);
            result.ModelId.Should().Be(SecondModel);
            _catalog.Requests.Should().Equal((CatalogTenant, SecondModel));
        }

        [Fact]
        public async Task C10_an_allowed_saved_model_without_a_key_fails()
        {
            _projects.Save("p", SecondModel);
            _keys.Answer = _ => ModelKeyLookup.Failed(TranslationModelCauses.NoKey);

            var result = await Resolver(Selection()).ResolveAsync("p");

            result.Cause.Should().Be(TranslationModelCauses.NoKey);
            result.ModelId.Should().Be(SecondModel);
        }

        [Fact]
        public async Task Q4_the_setting_is_read_at_most_once_per_project_per_5_minutes()
        {
            _projects.Save("p", SecondModel);
            var resolver = Resolver(Selection());

            await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => resolver.ResolveAsync("p")));
            _clock.Advance(TimeSpan.FromMinutes(4));
            await resolver.ResolveAsync("p");
            _projects.Reads.Should().Be(1);

            _clock.Advance(TimeSpan.FromMinutes(1));
            await resolver.ResolveAsync("p");
            _projects.Reads.Should().Be(2);
        }

        [Fact]
        public async Task H6_Q6_forgetting_a_project_makes_its_next_call_read_the_new_setting()
        {
            _projects.Save("p", SecondModel);
            _projects.Save("q", SecondModel);
            var resolver = Resolver(Selection());
            (await resolver.ResolveAsync("p")).ModelId.Should().Be(SecondModel);
            (await resolver.ResolveAsync("q")).ModelId.Should().Be(SecondModel);

            _projects.Save("p", null);
            _projects.Save("q", null);
            resolver.Forget("p");

            (await resolver.ResolveAsync("p")).ModelId.Should().Be(ModelId);
            (await resolver.ResolveAsync("q")).ModelId.Should().Be(SecondModel, "only the saving project's entry is dropped");
            _projects.ReadProjects.Should().Equal("p", "q", "p");
        }

        [Fact]
        public void Forgetting_a_project_without_an_entry_is_harmless()
        {
            var resolver = Resolver(Selection());

            resolver.Invoking(r => r.Forget("unknown")).Should().NotThrow();
            resolver.Invoking(r => r.Forget(null!)).Should().NotThrow();
            resolver.CachedProjectCount.Should().Be(0);
        }

        [Theory]
        [InlineData(null, ModelId)]
        [InlineData("", ModelId)]
        [InlineData(" " + SecondModel + " ", SecondModel)]
        [InlineData(RemovedModel, ModelId)]
        [InlineData("MODEL-SECOND-2", ModelId)]
        public void The_saved_model_is_chosen_only_when_allowed(string? saved, string expected)
        {
            var settings = LocalizationAiSettings.Read(Selection());

            TranslationModelResolver.ChooseModelId(saved, settings).Should().Be(expected);
        }
    }

    /// <summary>Spec #375 §6.3: the models list, the project setting and the save behind the three endpoints.</summary>
    public class LocalizationAiSettingsServiceTests
    {
        private const string SecondModel = "model-second-2";
        private const string RemovedModel = "model-removed-0";

        private readonly CountingCatalog _catalog = new();
        private readonly CountingProjectSettings _projects = new();
        private readonly ForgettingResolver _resolver = new();
        private readonly ManualTimeProvider _clock = new();

        public LocalizationAiSettingsServiceTests()
        {
            Localization.DomainService.Tests.Shared.TestBlocksContext.Set("project-a", "admin-1");
        }

        private sealed class ForgettingResolver : ITranslationModelResolver
        {
            public List<string> Forgotten { get; } = new();

            public Task<TranslationModelResolution> ResolveAsync(string projectId) =>
                throw new InvalidOperationException("the settings service never resolves");

            public void Forget(string projectId) => Forgotten.Add(projectId);
        }

        private LocalizationAiSettingsService Service(IConfiguration? settings = null) =>
            new(settings ?? Settings(allowed: new[] { SecondModel, ModelId }, extra: (LocalizationAiSettings.ModelSelectionEnabledKey, "true")),
                _catalog, _projects, _resolver, _clock);

        private static BlocksAgentModel Named(string id, string modelName, string? label = null) => new()
        {
            Id = id, ModelName = modelName, ModelNameLabel = label
        };

        [Theory]
        [InlineData("true", true)]
        [InlineData("True", true)]
        [InlineData("false", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void SelectionEnabled_reads_the_flag(string? value, bool expected)
        {
            Service(Settings(extra: (LocalizationAiSettings.ModelSelectionEnabledKey, value))).SelectionEnabled.Should().Be(expected);
        }

        [Fact]
        public async Task H1_Q5_models_come_in_allowed_order_with_label_fallback_and_default_flag_in_one_query()
        {
            _catalog.Names.Add(Named(ModelId, "gpt-4o-mini", "GPT-4o Mini"));
            _catalog.Names.Add(Named(SecondModel, "gpt-4.1", "  "));

            var models = await Service().GetModelsAsync(CancellationToken.None);

            models.Should().Equal(
                new LocalizationAiModel(SecondModel, "gpt-4.1", false),
                new LocalizationAiModel(ModelId, "GPT-4o Mini", true));
            _catalog.NameRequests.Should().ContainSingle();
            _catalog.NameRequests[0].Tenant.Should().Be(CatalogTenant);
            _catalog.NameRequests[0].ModelIds.Should().Equal(SecondModel, ModelId);
            _catalog.Reads.Should().Be(0, "no full entry with endpoint or key is read");
        }

        [Fact]
        public async Task Ex6_allowed_models_missing_from_the_catalogue_are_left_out()
        {
            _catalog.Names.Add(Named(ModelId, "gpt-4o-mini"));

            var models = await Service().GetModelsAsync(CancellationToken.None);

            models.Should().Equal(new LocalizationAiModel(ModelId, "gpt-4o-mini", true));
        }

        [Fact]
        public async Task Duplicate_allowed_ids_are_listed_once()
        {
            _catalog.Names.Add(Named(ModelId, "gpt-4o-mini"));

            var models = await Service(Settings(allowed: new[] { ModelId, ModelId })).GetModelsAsync(CancellationToken.None);

            models.Should().ContainSingle();
            _catalog.NameRequests[0].ModelIds.Should().Equal(ModelId);
        }

        [Fact]
        public async Task An_empty_catalogue_tenant_gives_no_models_without_a_read()
        {
            var models = await Service(Settings(catalogTenant: null)).GetModelsAsync(CancellationToken.None);

            models.Should().BeEmpty();
            _catalog.NameRequests.Should().BeEmpty();
        }

        [Fact]
        public async Task An_empty_allowed_list_gives_no_models_without_a_read()
        {
            var models = await Service(Settings(allowed: Array.Empty<string>())).GetModelsAsync(CancellationToken.None);

            models.Should().BeEmpty();
            _catalog.NameRequests.Should().BeEmpty();
        }

        [Fact]
        public async Task B5_a_catalogue_failure_is_not_caught()
        {
            _catalog.Throw = new TimeoutException("catalogue down");

            await Service().Invoking(s => s.GetModelsAsync(CancellationToken.None)).Should().ThrowAsync<TimeoutException>();
        }

        [Fact]
        public async Task H2_without_a_document_the_default_state_is_returned()
        {
            var view = await Service().GetSettingsAsync(CancellationToken.None);

            view.Should().Be(new LocalizationAiProjectSettingsView(null, true, ModelId, null, null));
            _projects.ReadProjects.Should().Equal("project-a");
        }

        [Fact]
        public async Task H2_the_saved_setting_of_the_callers_project_is_returned()
        {
            var at = new DateTime(2026, 12, 13, 18, 0, 0, DateTimeKind.Unspecified);
            _projects.Documents["project-a"] = new LocalizationAiProjectSettings { ModelId = SecondModel, UpdatedBy = "u1", UpdatedDate = at };
            _projects.Documents["project-b"] = new LocalizationAiProjectSettings { ModelId = RemovedModel };

            var view = await Service().GetSettingsAsync(CancellationToken.None);

            view.ModelId.Should().Be(SecondModel);
            view.IsAllowed.Should().BeTrue();
            view.DefaultModelId.Should().Be(ModelId);
            view.UpdatedBy.Should().Be("u1");
            view.UpdatedDate.Should().Be(at);
            view.UpdatedDate!.Value.Kind.Should().Be(DateTimeKind.Utc);
        }

        [Fact]
        public async Task H12_a_saved_model_that_is_no_longer_allowed_is_reported()
        {
            _projects.Save("project-a", RemovedModel);

            var view = await Service().GetSettingsAsync(CancellationToken.None);

            view.ModelId.Should().Be(RemovedModel);
            view.IsAllowed.Should().BeFalse();
            view.DefaultModelId.Should().Be(ModelId);
        }

        [Fact]
        public async Task A_saved_empty_model_reads_as_the_default()
        {
            _projects.Save("project-a", "");

            var view = await Service(Settings(defaultModelId: null)).GetSettingsAsync(CancellationToken.None);

            view.ModelId.Should().BeNull();
            view.IsAllowed.Should().BeTrue();
            view.DefaultModelId.Should().BeNull();
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData("", true)]
        [InlineData("   ", true)]
        [InlineData(ModelId, true)]
        [InlineData(" " + SecondModel + " ", true)]
        [InlineData(RemovedModel, false)]
        [InlineData("MODEL-MINI-1", false)]
        public void C6_only_blank_or_allowed_models_can_be_saved(string? modelId, bool expected)
        {
            Service().CanSave(modelId).Should().Be(expected);
        }

        [Fact]
        public void C6_an_over_long_value_cannot_be_saved()
        {
            Service().CanSave(new string('m', 10_000)).Should().BeFalse();
        }

        [Fact]
        public async Task H3_a_save_stores_the_trimmed_model_for_the_callers_project_and_drops_its_cached_model()
        {
            _clock.Advance(TimeSpan.FromHours(1));

            await Service().SaveAsync(" " + SecondModel + " ", CancellationToken.None);

            _projects.Saves.Should().Equal(("project-a", SecondModel, "admin-1", _clock.GetUtcNow().UtcDateTime));
            _resolver.Forgotten.Should().Equal("project-a");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public async Task H4_a_blank_save_stores_no_model(string? modelId)
        {
            await Service().SaveAsync(modelId, CancellationToken.None);

            _projects.Saves.Should().ContainSingle().Which.ModelId.Should().BeNull();
        }

        [Fact]
        public async Task A_failed_save_keeps_the_cached_model()
        {
            _projects.Throw = new InvalidOperationException("db down");

            await Service().Invoking(s => s.SaveAsync(ModelId, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
            _resolver.Forgotten.Should().BeEmpty();
        }

        [Fact]
        public void C8_a_listed_model_carries_only_id_name_and_isDefault()
        {
            typeof(LocalizationAiModel).GetProperties().Select(p => p.Name).Should().BeEquivalentTo("Id", "Name", "IsDefault");
            typeof(LocalizationAiProjectSettingsView).GetProperties().Select(p => p.Name)
                .Should().BeEquivalentTo("ModelId", "IsAllowed", "DefaultModelId", "UpdatedBy", "UpdatedDate");
        }
    }
}
