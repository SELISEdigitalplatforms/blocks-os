using Localization.DomainService.Repositories.LocalizationAi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Globalization;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// <see cref="ITranslationModelResolver"/> (spec #374 §6.4, §6.5). Steps, the first failing one ends it: a default
    /// model id, in the allowed list (no I/O so far), a catalogue tenant, the catalogue entry, a usable entry, a supported
    /// provider, for <c>azure</c> an <c>ApiVersion</c> from 2024-08-01 on (structured outputs), then the key. Steps from
    /// the catalogue tenant on run under their own <see cref="ResolutionTimeout"/>, before any gate slot or budget.
    /// Each project's result, success or failure, is kept for <see cref="CacheLifetime"/>; concurrent requests of one
    /// project share one resolution, and expired entries are removed whenever any project is looked up. A failure logs
    /// one warning when it is produced, so at most one per project and cause per period.
    /// <para>
    /// While <c>Ai:ModelSelectionEnabled</c> is on, the project's saved model (spec #375 §6.2) is read first, inside the
    /// same limit: an allowed saved model replaces the default, anything else leaves the default, and a failed read is
    /// <c>store_unreachable</c>. While it is off, no project setting is read.
    /// </para>
    /// </summary>
    public sealed class TranslationModelResolver : ITranslationModelResolver
    {
        public static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan ResolutionTimeout = TimeSpan.FromSeconds(5);

        public const string AzureProviderName = "azure";
        public const string OpenAiProviderName = "openai";

        /// <summary>The first Azure OpenAI API version with structured outputs.</summary>
        private static readonly DateOnly _firstStructuredOutputsVersion = new(2024, 8, 1);
        private const string PreviewSuffix = "-preview";
        private const string NoModelId = "none";

        private const string NotResolvedMessage =
            "Localization AI: Blocks Agents model not resolved for project {ProjectId} ({Cause}, model {ModelId}); this project uses the Azure fallback for 5 minutes";
        private const string NotResolvedWithTypeMessage =
            "Localization AI: Blocks Agents model not resolved for project {ProjectId} ({Cause}, model {ModelId}: {ExceptionType}); this project uses the Azure fallback for 5 minutes";

        private readonly IConfiguration _configuration;
        private readonly IBlocksAgentsModelCatalog _catalog;
        private readonly IBlocksAgentsModelKeyStore _keyStore;
        private readonly ILogger<TranslationModelResolver> _logger;
        private readonly TimeProvider _timeProvider;
        private readonly ILocalizationAiSettingsRepository? _projectSettings;
        private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);

        public TranslationModelResolver(IConfiguration configuration, IBlocksAgentsModelCatalog catalog, IBlocksAgentsModelKeyStore keyStore,
            ILogger<TranslationModelResolver> logger, TimeProvider? timeProvider = null,
            ILocalizationAiSettingsRepository? projectSettings = null)
        {
            _projectSettings = projectSettings;
            _configuration = configuration;
            _catalog = catalog;
            _keyStore = keyStore;
            _logger = logger;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        /// <summary>Projects with a cached or in-flight result (tests).</summary>
        internal int CachedProjectCount => _cache.Count;

        public async Task<TranslationModelResolution> ResolveAsync(string projectId)
        {
            projectId ??= string.Empty;
            var now = _timeProvider.GetUtcNow();
            foreach (var expired in _cache.Where(pair => pair.Value.IsExpired(now)))
                _cache.TryRemove(expired);

            while (true)
            {
                var entry = _cache.GetOrAdd(projectId, id => new CacheEntry(owner => ProduceAsync(id, owner)));
                if (!entry.IsExpired(now))
                    return await entry.Result.Value.ConfigureAwait(false);
                _cache.TryRemove(new KeyValuePair<string, CacheEntry>(projectId, entry));
            }
        }

        public void Forget(string projectId) => _cache.TryRemove(projectId ?? string.Empty, out _);

        private async Task<TranslationModelResolution> ProduceAsync(string projectId, CacheEntry entry)
        {
            TranslationModelResolution resolution;
            try
            {
                resolution = await ResolveUncachedAsync(projectId, LocalizationAiSettings.Read(_configuration)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Never cache a fault: a failure is a result like any other, and it expires.
                resolution = TranslationModelResolution.Failure(TranslationModelCauses.StoreUnreachable, null, ex.GetType().Name);
            }

            entry.ExpireAt(_timeProvider.GetUtcNow() + CacheLifetime);
            if (!resolution.Succeeded)
                LogNotResolved(projectId, resolution);
            return resolution;
        }

        private async Task<TranslationModelResolution> ResolveUncachedAsync(string projectId, LocalizationAiSettings settings)
        {
            var modelId = settings.DefaultModelId;
            var readsProject = settings.ModelSelectionEnabled && projectId.Length > 0 && _projectSettings != null;
            if (!readsProject && CheckModelId(settings, modelId) is { } failure)
                return failure;
            // With a project setting the model is only known once it is read.
            var reportedModelId = readsProject ? null : modelId;

            // The limit cancels the lookup; the wait is bounded too, in case a driver ignores the cancellation. The
            // lookup runs on the pool, so synchronous driver work (a tenant connection, a DNS lookup) is inside the
            // limit and outside the cache entry's lock. The source is disposed once the lookup has ended, also when
            // it ends after the wait was abandoned.
            var limit = new CancellationTokenSource(ResolutionTimeout, _timeProvider);
            var lookup = readsProject
                ? Task.Run(() => LookUpProjectModelAsync(projectId, settings, limit.Token), CancellationToken.None)
                : Task.Run(() => LookUpAsync(projectId, modelId, settings.CatalogTenantId, limit.Token), CancellationToken.None);
            _ = lookup.ContinueWith(static (ended, state) =>
            {
                ((CancellationTokenSource)state!).Dispose();
                _ = ended.Exception;
            }, limit, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            try
            {
                return await lookup.WaitAsync(ResolutionTimeout, _timeProvider).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                return TranslationModelResolution.Failure(TranslationModelCauses.Timeout, reportedModelId, nameof(TimeoutException));
            }
            catch (Exception ex)
            {
                // A failure raised after the limit fired; only the type is kept, as in the lookup.
                return TranslationModelResolution.Failure(TranslationModelCauses.StoreUnreachable, reportedModelId, ex.GetType().Name);
            }
        }

        /// <summary>Steps 1 and 2 (no I/O): a model id, and one in the allowed list.</summary>
        private static TranslationModelResolution? CheckModelId(LocalizationAiSettings settings, string modelId)
        {
            if (modelId.Length == 0)
                return TranslationModelResolution.Failure(TranslationModelCauses.NoDefaultModel, null);
            if (!settings.IsAllowed(modelId))
                return TranslationModelResolution.Failure(TranslationModelCauses.ModelNotAllowed, modelId);
            return null;
        }

        /// <summary>
        /// Model selection on: the project's saved model when it is allowed, else the default (no warning: the Configure
        /// card shows it), then steps 1 to 8. A failed read is <c>store_unreachable</c>.
        /// </summary>
        private async Task<TranslationModelResolution> LookUpProjectModelAsync(string projectId, LocalizationAiSettings settings,
            CancellationToken cancellationToken)
        {
            string? saved;
            try
            {
                saved = (await _projectSettings!.FindAsync(projectId, cancellationToken).ConfigureAwait(false))?.ModelId;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Only the type is kept, as in the catalogue lookup.
                return TranslationModelResolution.Failure(TranslationModelCauses.StoreUnreachable, null, ex.GetType().Name);
            }

            var modelId = ChooseModelId(saved, settings);
            if (CheckModelId(settings, modelId) is { } failure)
                return failure;
            return await LookUpAsync(projectId, modelId, settings.CatalogTenantId, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The saved model, trimmed, when it is set and allowed; otherwise the default model.</summary>
        internal static string ChooseModelId(string? savedModelId, LocalizationAiSettings settings)
        {
            var saved = savedModelId?.Trim() ?? string.Empty;
            return saved.Length > 0 && settings.IsAllowed(saved) ? saved : settings.DefaultModelId;
        }

        /// <summary>Steps 3 to 8: catalogue tenant, entry, provider, API version and key. A database or vault failure is <c>store_unreachable</c>.</summary>
        private async Task<TranslationModelResolution> LookUpAsync(string projectId, string modelId, string catalogTenantId,
            CancellationToken cancellationToken)
        {
            if (catalogTenantId.Length == 0)
                return TranslationModelResolution.Failure(TranslationModelCauses.NoCatalogTenant, modelId);

            try
            {
                var entry = await _catalog.FindAsync(catalogTenantId, modelId, cancellationToken).ConfigureAwait(false);
                var (cause, provider) = CheckEntry(entry);
                if (cause != null)
                    return TranslationModelResolution.Failure(cause, modelId);

                var key = await _keyStore.FindKeyAsync(modelId, projectId, catalogTenantId, entry!.ApiKeyInline, cancellationToken).ConfigureAwait(false);
                if (key.Cause != null)
                    return TranslationModelResolution.Failure(key.Cause, modelId);

                return TranslationModelResolution.Success(modelId, provider, entry.ModelName,
                    ChatCompletionsUrl(provider, entry.ApiBase, entry.ModelName, entry.ApiVersion),
                    provider == AzureProviderName ? ModelAuthHeader.ApiKey : ModelAuthHeader.Bearer, key.Key!);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Only the type is kept: a driver or vault message may name hosts, records or connection details.
                return TranslationModelResolution.Failure(TranslationModelCauses.StoreUnreachable, modelId, ex.GetType().Name);
            }
        }

        /// <summary>Steps 4 to 7 on the entry read: the failure cause, or null and the provider in lower case.</summary>
        internal static (string? Cause, string Provider) CheckEntry(BlocksAgentModel? entry)
        {
            if (entry == null)
                return (TranslationModelCauses.NoCatalogEntry, string.Empty);
            if (string.IsNullOrWhiteSpace(entry.ModelName) || !IsHttpUrl(entry.ApiBase))
                return (TranslationModelCauses.CatalogEntryInvalid, string.Empty);

            var provider = (entry.Provider ?? string.Empty).Trim().ToLowerInvariant();
            if (provider is not (AzureProviderName or OpenAiProviderName))
                return (TranslationModelCauses.UnsupportedProvider, provider);
            if (provider == AzureProviderName && !IsSupportedApiVersion(entry.ApiVersion))
                return (TranslationModelCauses.ApiVersion, provider);
            return (null, provider);
        }

        private static bool IsHttpUrl(string? value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        /// <summary>
        /// <c>yyyy-MM-dd</c> or <c>yyyy-MM-dd-preview</c> (suffix in any case), trimmed, read with the invariant culture,
        /// dated 2024-08-01 or later.
        /// </summary>
        internal static bool IsSupportedApiVersion(string? apiVersion)
        {
            var value = apiVersion?.Trim() ?? string.Empty;
            if (value.EndsWith(PreviewSuffix, StringComparison.OrdinalIgnoreCase))
                value = value[..^PreviewSuffix.Length];
            return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && date >= _firstStructuredOutputsVersion;
        }

        /// <summary>
        /// The chat-completions URL. <c>openai</c>: <c>{ApiBase}/chat/completions</c>. <c>azure</c> (Blocks Studio's
        /// deployment rule): a base that already names a deployment is kept; otherwise <c>/openai</c> is added unless the
        /// base ends with it, then <c>/deployments/{ModelName}</c>; then <c>/chat/completions?api-version=…</c>.
        /// </summary>
        internal static Uri ChatCompletionsUrl(string provider, string apiBase, string modelName, string? apiVersion)
        {
            var origin = apiBase.TrimEnd('/');
            if (provider == OpenAiProviderName)
                return new Uri(origin + "/chat/completions");

            var deployment = origin;
            if (!origin.Contains("/deployments", StringComparison.OrdinalIgnoreCase))
            {
                var openAi = origin.EndsWith("/openai", StringComparison.OrdinalIgnoreCase) ? origin : origin + "/openai";
                deployment = openAi + "/deployments/" + Uri.EscapeDataString(modelName);
            }
            return new Uri(deployment + "/chat/completions?api-version=" + Uri.EscapeDataString(apiVersion?.Trim() ?? string.Empty));
        }

        private void LogNotResolved(string projectId, TranslationModelResolution resolution)
        {
            var modelId = resolution.ModelId ?? NoModelId;
            if (resolution.ExceptionType == null)
                _logger.LogWarning(NotResolvedMessage, projectId, resolution.Cause, modelId);
            else
                _logger.LogWarning(NotResolvedWithTypeMessage, projectId, resolution.Cause, modelId, resolution.ExceptionType);
        }

        /// <summary>One project's result: produced once (single flight), then kept until its expiry.</summary>
        private sealed class CacheEntry
        {
            private long _expiresAtTicks = long.MaxValue;

            public CacheEntry(Func<CacheEntry, Task<TranslationModelResolution>> produce)
            {
                Result = new Lazy<Task<TranslationModelResolution>>(() => produce(this));
            }

            public Lazy<Task<TranslationModelResolution>> Result { get; }

            public void ExpireAt(DateTimeOffset at) => Volatile.Write(ref _expiresAtTicks, at.UtcTicks);

            /// <summary>Still in flight is never expired.</summary>
            public bool IsExpired(DateTimeOffset now) => Volatile.Read(ref _expiresAtTicks) <= now.UtcTicks;
        }
    }
}
