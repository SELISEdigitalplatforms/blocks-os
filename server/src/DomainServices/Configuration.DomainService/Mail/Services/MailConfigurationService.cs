using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Mail.Providers;
using Configuration.DomainService.Mail.RequestModel;
using Configuration.DomainService.Mail.ResponseModel;
using Configuration.DomainService.Mail.Template.Services;
using Configuration.DomainService.Organizations;
using Configuration.DomainService.Shared.Secrets;
using Configuration.DomainService.Shared.Services;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Blocks.Genesis.Entities.Os;

namespace Configuration.DomainService.Mail.Services
{
    /// <inheritdoc />
    public class MailConfigurationService : IMailConfigurationService
    {
        private const string MaskedSecretValue = "********";
        private const string ConfigurationNotFound = "Configuration not found";
        private const string ConfigurationIdField = "ConfigurationId";
        private const string OrganizationIdField = nameof(MailConfiguration.OrganizationId);
        private const string IsOrganizationDefaultField = nameof(MailConfiguration.IsOrganizationDefault);
        private const string IsProjectFallbackField = nameof(MailConfiguration.IsProjectFallback);
        private const string InboundProjectFallback = "An inbound configuration can't be the project default";
        private const string NotDefaultOrganizationProjectFallback = "Only a Default organization configuration can be the project default";
        private const string PlatformProjectFallback = "The platform default can't be the project default";
        private const string OrganizationsField = "Organizations";
        private const string AddField = "Add";

        /// <summary>The most organizations one <c>Mail/SetOrganizationDefaults</c> request may add, and may remove (D5).</summary>
        internal const int MaxOrganizationDefaultsPerRequest = 1000;

        private readonly IConfigurationRepository _configurationRepository;
        private readonly IMailConfigurationProviderRegistry _providers;
        private readonly IValidator<MailConfiguration> _validator;
        private readonly ILogger<MailConfigurationService> _logger;
        private readonly IOrganizationReader _organizations;
        private readonly IMailTemplateRepository _templates;

        public MailConfigurationService(
            IConfigurationRepository configurationRepository,
            IMailConfigurationProviderRegistry providers,
            IValidator<MailConfiguration> validator,
            ILogger<MailConfigurationService> logger,
            IOrganizationReader organizations,
            IMailTemplateRepository templates)
        {
            _configurationRepository = configurationRepository;
            _providers = providers;
            _validator = validator;
            _logger = logger;
            _organizations = organizations;
            _templates = templates;
        }

        public async Task<MailConfigurationMutationResult> SaveAsync(
            MailConfiguration configuration,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(configuration);

            _logger.LogInformation("Saving mail configuration start");

            // The caller's own id decides create versus edit. It is read before anything is
            // allocated, so a create cannot be turned into an edit of a record the caller never
            // named, and an edit of a missing record cannot quietly become a create.
            var isCreate = string.IsNullOrWhiteSpace(configuration.ConfigurationId);

            MailServerConfiguration? existing = null;
            if (!isCreate)
            {
                existing = await _configurationRepository
                    .GetMailConfigurationByIdAsync(configuration.ConfigurationId)
                    .ConfigureAwait(false);

                if (existing is null)
                {
                    _logger.LogInformation("Saving mail configuration end -- Configuration not found");
                    return MailConfigurationMutationResult.Invalid(ConfigurationIdField, ConfigurationNotFound);
                }

                // The default record is platform-provisioned and its credentials are never sent to
                // the browser, so a full edit could only blank them. The sender name is the one
                // field a project may change; everything else on the request is ignored.
                if (existing.IsDefault)
                {
                    return await SaveDefaultSenderNameAsync(existing, configuration.SenderName).ConfigureAwait(false);
                }
            }

            EnsureMayChangeProjectFallback(configuration, existing);

            if (!_providers.TryResolve(configuration.Provider, configuration.IsInbound, out var definition, out var providerError))
            {
                _logger.LogInformation("Saving mail configuration end -- Unsupported provider or direction");
                return MailConfigurationMutationResult.Invalid(providerError.Key, providerError.Value);
            }

            // Checked before any credential work. Switching a stored record's provider or
            // direction would leave its old credential owned by nobody, and would silently turn a
            // password configuration into an OAuth one or the reverse.
            if (existing is not null
                && (existing.Provider != configuration.Provider || existing.IsInbound != configuration.IsInbound))
            {
                _logger.LogInformation("Saving mail configuration end -- Provider or direction change rejected");
                return MailConfigurationMutationResult.Invalid(
                    "Provider",
                    "The provider and direction of an existing configuration cannot be changed.");
            }

            configuration.ConfigurationName = configuration.ConfigurationName?.Trim();
            definition.Normalize(configuration);

            // Read once and handed to both validation and the credential step, so they cannot
            // disagree about whether the stored secret is usable.
            var existingCredentialStatus = existing is null
                ? null
                : await definition.ResolveCredentialStatusAsync(existing, cancellationToken).ConfigureAwait(false);

            var errors = definition.Validate(configuration, existing, existingCredentialStatus);

            await AddSharedValidationErrorsAsync(configuration, errors, cancellationToken).ConfigureAwait(false);

            var organizationId = await ResolveOrganizationAsync(configuration, existing, errors, cancellationToken).ConfigureAwait(false);
            AddProjectFallbackErrors(configuration, organizationId, errors);

            if (errors.Count > 0)
            {
                _logger.LogInformation("Saving mail configuration end -- Validation Error");
                return MailConfigurationMutationResult.Invalid(errors);
            }

            // One id, allocated here and persisted as-is, so the id the caller gets back is the
            // id of the document. It is set on the request before the credential step because a
            // provider names the owning configuration in its secret's description.
            if (isCreate)
            {
                configuration.ConfigurationId = Guid.NewGuid().ToString();
            }

            MailCredentialResult credential;
            string? vaultFailureType = null;
            try
            {
                credential = await definition
                    .SaveCredentialAsync(configuration, existing, existingCredentialStatus, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SecretVaultException exception)
            {
                // Only the vault being unreachable becomes an availability answer. An
                // authorization or state failure is a different problem with a different fix, and
                // is left to the global filter to classify as 403/409/404.
                // The type only: a secret-store exception, or the vault error inside it, can name
                // the secret, and a reference must never reach a log.
                vaultFailureType = exception.GetType().Name;
                credential = MailCredentialResult.None;
            }

            if (vaultFailureType is not null)
            {
                _logger.LogError(
                    "Saving mail configuration end -- Secret store unavailable ({FailureType}) for configuration {ConfigurationId}",
                    vaultFailureType,
                    LogSafe.Value(configuration.ConfigurationId));

                return MailConfigurationMutationResult.SecretStoreUnavailable();
            }

            var entity = MapToEntity(configuration, existing, definition, credential.Reference, organizationId);

            try
            {
                await _configurationRepository.SaveMailConfigurationAsync(entity).ConfigureAwait(false);
            }
            catch
            {
                await CompensateUnsavedAsync(definition, credential, entity.ItemId, "save").ConfigureAwait(false);
                throw;
            }

            // After the save, so the new defaults exist before the old ones lose their marks.
            await ClearOtherDefaultsAfterSaveAsync(configuration, entity).ConfigureAwait(false);

            _logger.LogInformation("Saving mail configuration end -- Success");
            return MailConfigurationMutationResult.Success(entity.ItemId);
        }

        public async Task<MailConfigurationResponse?> GetAsync(
            GetMailConfigurationRequest request,
            CancellationToken cancellationToken = default)
        {
            var configuration = await _configurationRepository
                .GetMailConfigurationByNameForViewAsync(request.ConfigurationName)
                .ConfigureAwait(false);

            if (configuration is null)
            {
                return null;
            }

            var enabled = await EnabledListedOrganizationsAsync([configuration], scopedTo: null, cancellationToken).ConfigureAwait(false);
            return await ProjectAsync(configuration, enabled, scopedTo: null, cancellationToken).ConfigureAwait(false);
        }

        public async Task<MailConfigurationUsageResponse> GetUsageAsync(
            GetMailConfigurationUsageRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var configuration = string.IsNullOrWhiteSpace(request.ConfigurationId)
                ? null
                : await _configurationRepository.GetMailConfigurationByIdAsync(request.ConfigurationId).ConfigureAwait(false);

            if (configuration is null)
            {
                return new MailConfigurationUsageResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { [ConfigurationIdField] = ConfigurationNotFound }
                };
            }

            var templateCount = await _templates.CountByMailConfigurationIdAsync(configuration.ItemId).ConfigureAwait(false);
            return new MailConfigurationUsageResponse { IsSuccess = true, TemplateCount = templateCount };
        }

        public async Task<List<MailConfigurationResponse>> GetAllAsync(
            GetAllMailConfigurationsRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            // No organization asked for: every configuration, as before organizations existed.
            var organizationId = string.IsNullOrWhiteSpace(request.OrganizationId) ? null : request.OrganizationId;
            var configurations = await _configurationRepository.GetAllMailConfigurationsAsync(organizationId).ConfigureAwait(false);

            // An organization's own list shows only whether that organization is on each configuration's list (D3):
            // the other organizations' assignments are not its business (C10). A caller confined to an organization
            // gets that organization's view whatever it asks for.
            var scopedTo = CallerOrganization.Confined()
                ?? (organizationId is null || OrganizationIds.Normalize(organizationId) == OrganizationIds.Default
                    ? null
                    : organizationId);
            var enabled = await EnabledListedOrganizationsAsync(configurations, scopedTo, cancellationToken).ConfigureAwait(false);

            // Sequential on purpose: the provider resolves status through the scoped
            // ISecretService, which is not documented as safe for concurrent use.
            var responses = new List<MailConfigurationResponse>(configurations.Count);
            foreach (var configuration in configurations)
            {
                responses.Add(await ProjectAsync(configuration, enabled, scopedTo, cancellationToken).ConfigureAwait(false));
            }

            return responses;
        }

        public async Task<MailConfigurationMutationResult> DeleteAsync(
            DeleteMailConfigurationRequest request,
            CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Deleting mail configuration start");

            var config = await _configurationRepository
                .GetMailConfigurationByIdAsync(request.ConfigurationId)
                .ConfigureAwait(false);

            if (config is null)
            {
                _logger.LogInformation("Deleting mail configuration end -- Configuration not found");
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, ConfigurationNotFound);
            }

            var hasDefinition = _providers.TryGet(config.Provider, out var definition);

            // The credential goes first. If it cannot be retired the configuration stays in
            // place, still pointing at it, rather than being deleted and stranding a live secret
            // that nothing references any more. A credential that is already archived or purged
            // is tolerated, and remembered as not retired by this call.
            var retiredHere = false;
            string? vaultFailureType = null;
            if (hasDefinition)
            {
                try
                {
                    retiredHere = await definition
                        .DeleteCredentialAsync(definition.CredentialReferenceOf(config), cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (SecretVaultException exception)
                {
                    vaultFailureType = exception.GetType().Name;
                }
            }

            if (vaultFailureType is not null)
            {
                _logger.LogError(
                    "Deleting mail configuration end -- Secret store unavailable ({FailureType}) for configuration {ConfigurationId}",
                    vaultFailureType,
                    LogSafe.Value(config.ItemId));

                return MailConfigurationMutationResult.SecretStoreUnavailable();
            }

            try
            {
                await _configurationRepository.DeleteMailConfigurationAsync(request.ConfigurationId).ConfigureAwait(false);
            }
            catch
            {
                // Only a secret this call archived is put back. One that was already archived
                // before the delete stays archived: restoring it would revive a secret someone
                // deliberately took out of service.
                if (retiredHere)
                {
                    await RestoreAfterFailedDeleteAsync(definition, config, cancellationToken).ConfigureAwait(false);
                }
                throw;
            }

            _logger.LogInformation("Deleting mail configuration end -- Success");
            return MailConfigurationMutationResult.Success(request.ConfigurationId);
        }

        public async Task<MailConfigurationMutationResult> DuplicateAsync(
            DuplicateMailConfigurationRequest request,
            CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Duplicating mail configuration start");

            var config = await _configurationRepository
                .GetMailConfigurationByIdAsync(request.ConfigurationId)
                .ConfigureAwait(false);

            if (config is null)
            {
                _logger.LogInformation("Duplicating mail configuration end -- Configuration not found");
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, ConfigurationNotFound);
            }

            // The default record is platform-provisioned: its credentials belong to the platform,
            // not the project. A copy would read the platform password and store it as a secret
            // the project can read back, so it is refused before any secret call or write.
            if (config.IsDefault)
            {
                _logger.LogInformation("Duplicating mail configuration end -- Default configuration cannot be duplicated");
                return MailConfigurationMutationResult.Invalid(
                    ConfigurationIdField,
                    "The default configuration cannot be duplicated.");
            }

            if (!_providers.TryGet(config.Provider, out var definition))
            {
                _logger.LogInformation("Duplicating mail configuration end -- Unsupported provider");
                return MailConfigurationMutationResult.Invalid("Provider", "Unsupported mail service provider.");
            }

            var errors = definition.ValidateDuplicate(config, request);
            if (errors.Count > 0)
            {
                _logger.LogInformation("Duplicating mail configuration end -- Validation Error");
                return MailConfigurationMutationResult.Invalid(errors);
            }

            // Built before the credential step so the copy's own id and name are what its new
            // secret's description records.
            var newConfig = CopyForDuplicate(config, definition);

            MailCredentialResult credential;
            string? vaultFailureType = null;
            try
            {
                credential = await definition.DuplicateCredentialAsync(config, newConfig, request, cancellationToken).ConfigureAwait(false);
            }
            catch (SecretVaultException exception)
            {
                vaultFailureType = exception.GetType().Name;
                credential = MailCredentialResult.None;
            }

            if (vaultFailureType is not null)
            {
                _logger.LogError(
                    "Duplicating mail configuration end -- Secret store unavailable ({FailureType}) for configuration {ConfigurationId}",
                    vaultFailureType,
                    LogSafe.Value(config.ItemId));

                return MailConfigurationMutationResult.SecretStoreUnavailable();
            }

            if (credential.Error is { } credentialError)
            {
                _logger.LogInformation("Duplicating mail configuration end -- Source credential unavailable");
                return MailConfigurationMutationResult.Invalid(credentialError.Key, credentialError.Value);
            }

            definition.ApplyCredential(newConfig, credential.Reference);

            try
            {
                await _configurationRepository.SaveMailConfigurationAsync(newConfig).ConfigureAwait(false);
            }
            catch
            {
                await CompensateUnsavedAsync(definition, credential, newConfig.ItemId, "duplicate").ConfigureAwait(false);
                throw;
            }

            _logger.LogInformation("Duplicating mail configuration end -- Success");
            return MailConfigurationMutationResult.Success(newConfig.ItemId);
        }

        public async Task<MailConfigurationMutationResult> SetProjectFallbackAsync(
            SetProjectFallbackRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            // The project default applies to every organization: a confined caller never changes it (403).
            CallerOrganization.EnsureUnconfined();

            var errors = new Dictionary<string, string>();
            if (string.IsNullOrWhiteSpace(request.ConfigurationId))
            {
                errors[ConfigurationIdField] = "Invalid or missing ConfigurationId";
            }
            if (request.IsProjectFallback is null)
            {
                errors[IsProjectFallbackField] = "Invalid or missing IsProjectFallback";
            }
            if (errors.Count > 0)
            {
                return MailConfigurationMutationResult.Invalid(errors);
            }

            var configurationId = request.ConfigurationId!;
            var isProjectFallback = request.IsProjectFallback!.Value;

            var existing = await _configurationRepository
                .GetMailConfigurationByIdAsync(configurationId)
                .ConfigureAwait(false);
            if (existing is null)
            {
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, ConfigurationNotFound);
            }

            if (isProjectFallback && ProjectFallbackRefusal(existing.IsInbound, existing.OrganizationId, existing.IsDefault) is { } refusal)
            {
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, refusal);
            }

            // Already in the asked-for state: the configuration is not written. Setting the mark again still
            // settles marks a failed clear left on others (C9); it touches only marks saved before this one.
            if (existing.IsProjectFallback == isProjectFallback)
            {
                if (isProjectFallback)
                {
                    await ClearOtherProjectFallbacksAsync(existing.ItemId, existing.LastUpdatedDate).ConfigureAwait(false);
                }
                return MailConfigurationMutationResult.Success(existing.ItemId);
            }

            var savedAt = DateTime.UtcNow;
            var written = await _configurationRepository
                .SetMailProjectFallbackAsync(existing.ItemId, isProjectFallback, savedAt, BlocksContext.GetContext()?.UserId ?? "")
                .ConfigureAwait(false);

            // Deleted since the lookup, or outside the policy's edit filter: nothing changed, so the other
            // configurations keep their marks too.
            if (!written)
            {
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, ConfigurationNotFound);
            }

            if (isProjectFallback)
            {
                // After the write, so the new project default exists before the old one loses its mark.
                await ClearOtherProjectFallbacksAsync(existing.ItemId, savedAt).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "Project default {Change} for configuration {ConfigurationId}",
                isProjectFallback ? "set" : "removed",
                LogSafe.Value(existing.ItemId));
            return MailConfigurationMutationResult.Success(existing.ItemId);
        }

        public async Task<MailConfigurationMutationResult> SetOrganizationDefaultsAsync(
            SetOrganizationDefaultsRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            // The lists span organizations: a confined caller never changes them (403, C1).
            CallerOrganization.EnsureUnconfined();

            if (string.IsNullOrWhiteSpace(request.ConfigurationId))
            {
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, "Invalid or missing ConfigurationId");
            }

            var existing = await _configurationRepository
                .GetMailConfigurationByIdAsync(request.ConfigurationId)
                .ConfigureAwait(false);
            if (existing is null)
            {
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, ConfigurationNotFound);
            }

            var add = NormalizeOrganizationIds(request.Add);
            var remove = NormalizeOrganizationIds(request.Remove);

            if (OrganizationDefaultsRefusal(existing, add.Count > 0) is { } refusal)
            {
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, refusal);
            }
            if (OrganizationDefaultsRequestError(add, remove) is { } requestError)
            {
                return MailConfigurationMutationResult.Invalid(OrganizationsField, requestError);
            }

            // One organization read covers both the added ids (C8) and the stored ones no longer enabled (C9, D4).
            var stored = existing.DefaultForOrganizationIds ?? [];
            var enabled = await _organizations
                .GetEnabledAmongAsync(add.Union(stored, StringComparer.Ordinal).ToList(), cancellationToken)
                .ConfigureAwait(false);
            if (!add.All(enabled.Contains))
            {
                return MailConfigurationMutationResult.Invalid(AddField, "Some organizations were not found or are disabled");
            }

            var stale = stored.Where(id => !enabled.Contains(id));
            var pulled = remove.Union(stale, StringComparer.Ordinal).ToList();

            // Pull from the others first (D13): a failure after it leaves an organization on no list, never on two,
            // and a retry of the same request reaches the intended state (C12).
            if (add.Count > 0)
            {
                await _configurationRepository
                    .PullMailOrganizationDefaultsFromOthersAsync(existing.ItemId, add)
                    .ConfigureAwait(false);
            }

            var written = await _configurationRepository
                .AddMailOrganizationDefaultsAsync(existing.ItemId, add, DateTime.UtcNow, BlocksContext.GetContext()?.UserId ?? "")
                .ConfigureAwait(false);

            // Deleted since the lookup, or outside the policy's edit filter. The pull from the others may already have
            // run: those organizations are then on no list, as after any partial failure (C12), and use their own
            // default, the project default or the platform default.
            if (!written)
            {
                return MailConfigurationMutationResult.Invalid(ConfigurationIdField, ConfigurationNotFound);
            }

            if (pulled.Count > 0)
            {
                await _configurationRepository
                    .PullMailOrganizationDefaultsAsync(existing.ItemId, pulled)
                    .ConfigureAwait(false);
            }

            _logger.LogInformation(
                "Organization defaults changed for configuration {ConfigurationId}: {Added} added, {Removed} removed",
                LogSafe.Value(existing.ItemId),
                add.Count,
                pulled.Count);
            return MailConfigurationMutationResult.Success(existing.ItemId);
        }

        /// <summary>Trimmed, distinct (ordinal), without blanks and without the Default organization, which is never listed.</summary>
        private static List<string> NormalizeOrganizationIds(List<string>? organizationIds) =>
            (organizationIds ?? [])
                .Select(id => id?.Trim())
                .Where(id => !string.IsNullOrEmpty(id) && id != OrganizationIds.Default)
                .Select(id => id!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Why the configuration can't carry the list (§6 order: inbound, organization, platform record, project default
        /// when adding), or null when it can. A remove-only request on the project default is allowed (C4).
        /// </summary>
        private static string? OrganizationDefaultsRefusal(MailServerConfiguration configuration, bool adds)
        {
            if (configuration.IsInbound)
            {
                return "An inbound configuration can't be an organization default";
            }
            if (OrganizationIds.Normalize(configuration.OrganizationId) != OrganizationIds.Default)
            {
                return "Only a Default organization configuration can be shared as an organization default";
            }
            if (configuration.IsDefault)
            {
                return "The platform default can't be assigned to organizations";
            }
            return adds && configuration.IsProjectFallback ? "The project default already applies to every organization" : null;
        }

        /// <summary>The request's own errors after normalization (C5, C6, C7), or null.</summary>
        private static string? OrganizationDefaultsRequestError(List<string> add, List<string> remove)
        {
            if (add.Count == 0 && remove.Count == 0)
            {
                return "Select at least one organization";
            }
            if (add.Count > MaxOrganizationDefaultsPerRequest || remove.Count > MaxOrganizationDefaultsPerRequest)
            {
                return $"No more than {MaxOrganizationDefaultsPerRequest} organizations per request";
            }
            return add.Intersect(remove, StringComparer.Ordinal).Any()
                ? "An organization can't be added and removed at once"
                : null;
        }

        /// <summary>
        /// Which listed organizations are enabled, in one read over the union of the lists, and no read when every list
        /// is empty (§5). An organization-scoped read asks only about that organization.
        /// </summary>
        private async Task<IReadOnlySet<string>> EnabledListedOrganizationsAsync(
            IReadOnlyCollection<MailServerConfiguration> configurations,
            string? scopedTo,
            CancellationToken cancellationToken)
        {
            var listed = configurations
                .SelectMany(configuration => configuration.DefaultForOrganizationIds ?? [])
                .Where(id => scopedTo is null || id == scopedTo)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            return listed.Count == 0
                ? new HashSet<string>(StringComparer.Ordinal)
                : await _organizations.GetEnabledAmongAsync(listed, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// The configuration's list as a browser sees it: enabled organizations only (C9), and for an organization-scoped
        /// read only that organization, or nothing (C10).
        /// </summary>
        private static List<string> ListedOrganizations(MailServerConfiguration entity, IReadOnlySet<string> enabledOrganizations, string? scopedTo) =>
            (entity.DefaultForOrganizationIds ?? [])
                .Where(id => enabledOrganizations.Contains(id) && (scopedTo is null || id == scopedTo))
                .Distinct(StringComparer.Ordinal)
                .ToList();

        /// <summary>The project default spans organizations, so only an unconfined caller may change it (403).</summary>
        private static void EnsureMayChangeProjectFallback(MailConfiguration configuration, MailServerConfiguration? existing)
        {
            if (configuration.IsProjectFallback is { } requested && requested != (existing?.IsProjectFallback ?? false))
            {
                CallerOrganization.EnsureUnconfined();
            }
        }

        /// <summary>
        /// Clears the organization's other default marks, and every other project-default mark when the save asked
        /// for it; both best effort.
        /// </summary>
        private async Task ClearOtherDefaultsAfterSaveAsync(MailConfiguration configuration, MailServerConfiguration entity)
        {
            await ClearOtherOrganizationDefaultsAsync(entity).ConfigureAwait(false);
            if (configuration.IsProjectFallback == true)
            {
                await ClearOtherProjectFallbacksAsync(entity.ItemId, entity.LastUpdatedDate).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Why a configuration can't be the project default, or null when it can: it must be outbound, of the
        /// Default organization, and not the platform record.
        /// </summary>
        private static string? ProjectFallbackRefusal(bool isInbound, string? organizationId, bool isPlatformDefault)
        {
            if (isInbound)
            {
                return InboundProjectFallback;
            }
            if (OrganizationIds.Normalize(organizationId) != OrganizationIds.Default)
            {
                return NotDefaultOrganizationProjectFallback;
            }
            return isPlatformDefault ? PlatformProjectFallback : null;
        }

        /// <summary>
        /// Clears the project-default mark on every other configuration once one is set.
        /// </summary>
        /// <remarks>
        /// The mark is already written, so a failure here must not fail the request: the project keeps two marks,
        /// sends pick the lowest id meanwhile, and the next set settles them. Logged with the configuration id and
        /// the failure type only.
        /// </remarks>
        private async Task ClearOtherProjectFallbacksAsync(string configurationId, DateTime savedAt)
        {
            string? failureType = null;
            try
            {
                await _configurationRepository
                    .ClearOtherProjectFallbacksAsync(configurationId, savedAt)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failureType = exception.GetType().Name;
            }

            if (failureType is not null)
            {
                _logger.LogWarning(
                    "Project default -- the other configurations' project default marks could not be cleared ({FailureType}) for configuration {ConfigurationId}",
                    failureType,
                    LogSafe.Value(configurationId));
            }
        }

        /// <summary>
        /// The organization the saved configuration belongs to, adding an error when the request
        /// can't have it, and checking the organization-default mark.
        /// </summary>
        /// <remarks>
        /// A create takes the request's organization, which must be the Default organization or an
        /// enabled organization of the project. An edit keeps the stored one (missing or empty is
        /// the Default organization): sending another is an error, and sending none keeps it, so
        /// callers that predate organizations can still edit.
        /// </remarks>
        private async Task<string> ResolveOrganizationAsync(
            MailConfiguration configuration,
            MailServerConfiguration? existing,
            IDictionary<string, string> errors,
            CancellationToken cancellationToken)
        {
            if (configuration.IsInbound && configuration.IsOrganizationDefault == true)
            {
                errors[IsOrganizationDefaultField] = "An inbound configuration can't be the organization default";
            }

            var requested = OrganizationIds.Normalize(configuration.OrganizationId);

            if (existing is not null)
            {
                var stored = OrganizationIds.Normalize(existing.OrganizationId);
                if (!string.IsNullOrWhiteSpace(configuration.OrganizationId) && requested != stored)
                {
                    errors[OrganizationIdField] = "A configuration's organization can't be changed";
                }
                return stored;
            }

            // The Default organization is not an IAM record, so there is nothing to look up.
            if (requested != OrganizationIds.Default
                && !await _organizations.ExistsEnabledAsync(requested, cancellationToken).ConfigureAwait(false))
            {
                errors[OrganizationIdField] = "Organization not found";
            }
            return requested;
        }

        /// <summary>
        /// Refuses a project-default mark the configuration can't carry: inbound, or not of the Default organization
        /// (the create's requested organization, the edit's stored one). The platform record never gets here: its
        /// sender-name-only save ignores the mark.
        /// </summary>
        private static void AddProjectFallbackErrors(MailConfiguration configuration, string organizationId, IDictionary<string, string> errors)
        {
            if (configuration.IsProjectFallback == true
                && ProjectFallbackRefusal(configuration.IsInbound, organizationId, isPlatformDefault: false) is { } refusal)
            {
                errors[IsProjectFallbackField] = refusal;
            }
        }

        /// <summary>
        /// Adds the shared validator's errors to the provider's, which win a collision.
        /// </summary>
        private async Task AddSharedValidationErrorsAsync(
            MailConfiguration configuration,
            IDictionary<string, string> errors,
            CancellationToken cancellationToken)
        {
            var sharedResult = await _validator.ValidateAsync(configuration, cancellationToken).ConfigureAwait(false);

            // Provider rules win a collision: they are the specific statement about this
            // request, and the generic message would be the more confusing of the two.
            foreach (var failure in sharedResult.Errors.Where(failure => !errors.ContainsKey(failure.PropertyName)))
            {
                errors[failure.PropertyName] = failure.ErrorMessage;
            }
        }

        /// <summary>
        /// Clears the organization's other default marks once a new default is saved; nothing for a
        /// configuration that isn't its organization's default.
        /// </summary>
        /// <remarks>
        /// The configuration is already written, so a failure here must not report the save as
        /// failed: the organization keeps two marks until its next default save settles them, and
        /// that is logged for an operator. The exception is logged whole: this update touches only
        /// the default flag and carries no credential reference.
        /// </remarks>
        private async Task ClearOtherOrganizationDefaultsAsync(MailServerConfiguration entity)
        {
            if (!entity.IsOrganizationDefault)
            {
                return;
            }

            try
            {
                await _configurationRepository
                    .ClearOtherOrganizationDefaultsAsync(entity.OrganizationId, entity.ItemId, entity.LastUpdatedDate)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "Saving mail configuration -- the organization's other default marks could not be cleared for configuration {ConfigurationId}",
                    LogSafe.Value(entity.ItemId));
            }
        }

        /// <summary>
        /// Updates the sender name of the default configuration and nothing else.
        /// </summary>
        private async Task<MailConfigurationMutationResult> SaveDefaultSenderNameAsync(
            MailServerConfiguration existing,
            string? senderName)
        {
            if (existing.IsInbound)
            {
                _logger.LogInformation("Saving mail configuration end -- Default inbound configuration is read-only");
                return MailConfigurationMutationResult.Invalid(
                    ConfigurationIdField,
                    "The default configuration cannot be changed.");
            }

            senderName = senderName?.Trim();
            if (string.IsNullOrEmpty(senderName) || senderName.Length < 3 || senderName.Length > 100)
            {
                _logger.LogInformation("Saving mail configuration end -- Validation Error");
                return MailConfigurationMutationResult.Invalid(
                    nameof(MailConfiguration.SenderName),
                    "Sender name must be between 3 and 100 characters.");
            }

            // A targeted update rather than a replace: the entity ignores unmapped elements on read,
            // so writing it back whole would drop anything provisioning stored that it does not map.
            await _configurationRepository
                .UpdateMailSenderNameAsync(
                    existing.ItemId,
                    senderName,
                    DateTime.UtcNow,
                    BlocksContext.GetContext()?.UserId ?? "")
                .ConfigureAwait(false);

            _logger.LogInformation("Saving mail configuration end -- Success");
            return MailConfigurationMutationResult.Success(existing.ItemId);
        }

        /// <summary>
        /// Copies the request's non-secret fields onto the stored document, then lets the provider
        /// store the credential reference in the field it owns.
        /// </summary>
        /// <remarks>
        /// Provider-agnostic: the flat fields stay the persistence contract for every provider,
        /// and a provider's own fields ride along because they exist on both shapes. That is what
        /// keeps pre-existing Amazon SES and Zoho documents round-tripping untouched — nothing is
        /// moved, renamed, or written through a discriminator.
        /// </remarks>
        private static MailServerConfiguration MapToEntity(
            MailConfiguration configuration,
            MailServerConfiguration? existing,
            IMailConfigurationProvider definition,
            string? credentialReference,
            string organizationId)
        {
            var entity = existing ?? new MailServerConfiguration
            {
                ItemId = configuration.ConfigurationId,
                CreatedDate = DateTime.UtcNow
            };

            entity.LastUpdatedDate = DateTime.UtcNow;
            entity.Host = configuration.Host ?? string.Empty;
            entity.Port = configuration.Port;
            entity.Name = configuration.ConfigurationName;
            entity.SenderName = configuration.SenderName;
            entity.SenderUserName = configuration.SenderUserName ?? string.Empty;
            entity.SenderAddress = configuration.SenderAddress;

            // Never the request's plaintext: a password lives only in Blocks Secrets, and a record
            // saved before that loses its document copy here, on the save that links its secret.
            entity.AccountPassword = string.Empty;
            entity.EnableSSL = configuration.EnableSSL;
            entity.CreatedBy = BlocksContext.GetContext()?.UserId ?? "";
            entity.LastUpdatedBy = BlocksContext.GetContext()?.UserId ?? "";
            entity.IsInbound = configuration.IsInbound;
            entity.Provider = configuration.Provider;
            entity.IsEnableSnsConfiguration = configuration.IsEnableSnsConfiguration;
            entity.AuthenticationType = configuration.AuthenticationType;
            entity.SecurityMode = configuration.SecurityMode;
            entity.TenantId = configuration.TenantId;
            entity.ClientId = configuration.ClientId;
            entity.MailboxAddress = configuration.MailboxAddress;
            entity.OrganizationId = organizationId;
            entity.IsOrganizationDefault = !configuration.IsInbound
                && (configuration.IsOrganizationDefault ?? existing?.IsOrganizationDefault ?? false);
            entity.IsProjectFallback = !configuration.IsInbound
                && (configuration.IsProjectFallback ?? existing?.IsProjectFallback ?? false);

            // Only ever a reference, and only one the provider just handed back, in the field of
            // the provider's own mode. The plaintext on the request is not assigned anywhere here.
            definition.ApplyCredential(entity, credentialReference);

            return entity;
        }

        /// <summary>
        /// The copy's non-secret fields. It carries no password and no reference until the
        /// provider applies the copy's own credential.
        /// </summary>
        private static MailServerConfiguration CopyForDuplicate(
            MailServerConfiguration source,
            IMailConfigurationProvider definition) => new()
            {
                ItemId = Guid.NewGuid().ToString(),
                CreatedDate = DateTime.UtcNow,
                LastUpdatedDate = DateTime.UtcNow,
                CreatedBy = BlocksContext.GetContext()?.UserId,
                LastUpdatedBy = BlocksContext.GetContext()?.UserId,
                Tags = source.Tags,
                Name = source.Name + " - Copy",
                Host = source.Host,
                Port = source.Port,
                EnableSSL = source.EnableSSL,
                SenderName = source.SenderName,
                SenderAddress = source.SenderAddress,
                SenderUserName = source.SenderUserName,
                AccountPassword = string.Empty,
                UseDefaultCredentials = source.UseDefaultCredentials,
                SmtpClient = source.SmtpClient,
                IsDefault = source.IsDefault && definition.DuplicateInheritsDefault,
                Provider = source.Provider,
                IsInbound = source.IsInbound,
                IsEnableSnsConfiguration = source.IsEnableSnsConfiguration,
                AuthenticationType = source.AuthenticationType,
                SecurityMode = source.SecurityMode,
                TenantId = source.TenantId,
                ClientId = source.ClientId,
                MailboxAddress = source.MailboxAddress,

                // The copy stays in the source's organization but is never its default: an
                // organization has one.
                OrganizationId = OrganizationIds.Normalize(source.OrganizationId),
                IsOrganizationDefault = false,

                // Likewise never the project default: a project has one. Nor any organization's default: an
                // organization is on one list at most (H16).
                IsProjectFallback = false,
                DefaultForOrganizationIds = null
            };

        /// <summary>
        /// An outbound default with no credential of its own: the project's copy of the platform default, sent with
        /// the root tenant's record. Keep in step with <c>PlatformMailConfigurationSource.IsPlatformCopy</c>.
        /// </summary>
        internal static bool IsPlatformCopy(MailServerConfiguration entity) =>
            entity.IsDefault
            && !entity.IsInbound
            && string.IsNullOrEmpty(entity.AccountPasswordReference)
            && string.IsNullOrEmpty(entity.AccountPassword)
            && string.IsNullOrEmpty(entity.ClientSecretReference);

        /// <summary>
        /// Builds the browser-facing view of a stored record, including the linked secret's
        /// status where the provider shows one.
        /// </summary>
        /// <remarks>
        /// The status costs one metadata read, so it is resolved only when the provider says the
        /// response shows it (Office 365 OAuth). Password records show a fixed mask and make no
        /// secret-store call at all.
        /// </remarks>
        private async Task<MailConfigurationResponse> ProjectAsync(
            MailServerConfiguration entity,
            IReadOnlySet<string> enabledOrganizations,
            string? scopedTo,
            CancellationToken cancellationToken)
        {
            var response = new MailConfigurationResponse
            {
                ItemId = entity.ItemId,
                CreatedDate = entity.CreatedDate,
                LastUpdatedDate = entity.LastUpdatedDate,
                CreatedBy = entity.CreatedBy,
                LastUpdatedBy = entity.LastUpdatedBy,
                Tags = entity.Tags,
                Name = entity.Name,
                Host = entity.Host,
                Port = entity.Port,
                EnableSSL = entity.EnableSSL,
                SenderName = entity.SenderName,
                SenderAddress = entity.SenderAddress,
                SenderUserName = entity.SenderUserName,
                UseDefaultCredentials = entity.UseDefaultCredentials,
                SmtpClient = entity.SmtpClient,
                IsDefault = entity.IsDefault,
                IsInbound = entity.IsInbound,
                IsPlatformManaged = IsPlatformCopy(entity),
                Provider = entity.Provider,
                OrganizationId = OrganizationIds.Normalize(entity.OrganizationId),
                IsOrganizationDefault = entity.IsOrganizationDefault,
                IsProjectFallback = entity.IsProjectFallback,
                DefaultForOrganizationIds = ListedOrganizations(entity, enabledOrganizations, scopedTo),
                IsEnableSnsConfiguration = entity.IsEnableSnsConfiguration,
                AuthenticationType = entity.AuthenticationType,
                SecurityMode = entity.SecurityMode,

                // The existing mask is the default so an unregistered provider cannot accidentally
                // return a real password; a definition then decides what its own fields look like.
                AccountPassword = MaskedSecretValue
            };

            if (_providers.TryGet(entity.Provider, out var definition))
            {
                var credentialStatus = definition.ProjectsCredentialStatus(entity)
                    ? await definition.ResolveCredentialStatusAsync(entity, cancellationToken).ConfigureAwait(false)
                    : null;
                definition.ProjectResponse(entity, response, credentialStatus);
            }

            return response;
        }

        /// <summary>
        /// Retires a credential this operation created when the write that would reference it
        /// failed. Every failure here is logged and swallowed so the write failure is what propagates.
        /// </summary>
        /// <remarks>
        /// Only a created credential is compensated. Undoing a rotation would need the previous
        /// plaintext, which the caller no longer holds and this service never keeps — so a failed
        /// write after a rotation leaves the new value in place and the configuration unchanged,
        /// which is recoverable by retrying the edit.
        /// <para>
        /// A write can fail after the server applied it (a lost acknowledgement), and retiring the
        /// secret then would leave the stored document pointing at an archived secret. So the
        /// document is read back first, as service registration does, and the secret is kept when
        /// the stored document already references it or the read-back itself fails: an orphaned
        /// secret is recoverable, a configuration that can no longer authenticate is not.
        /// </para>
        /// </remarks>
        private async Task CompensateUnsavedAsync(
            IMailConfigurationProvider definition,
            MailCredentialResult credential,
            string configurationId,
            string operation)
        {
            if (!credential.Created || string.IsNullOrEmpty(credential.Reference))
            {
                return;
            }

            var loggedConfigurationId = LogSafe.Value(configurationId);
            bool storedReferencesSecret;
            string? readBackFailureType = null;
            try
            {
                var stored = await _configurationRepository.GetMailConfigurationByIdAsync(configurationId).ConfigureAwait(false);
                storedReferencesSecret = stored is not null
                    && string.Equals(definition.CredentialReferenceOf(stored), credential.Reference, StringComparison.Ordinal);
            }
            catch (Exception exception)
            {
                // Only the type name leaves the catch: the exception message can carry the reference.
                storedReferencesSecret = false;
                readBackFailureType = exception.GetType().Name;
            }

            if (readBackFailureType is not null)
            {
                _logger.LogWarning(
                    "Mail configuration {Operation} failed and the configuration could not be read back ({FailureType}); its new secret is kept. Reconcile configuration {ConfigurationId}.",
                    operation,
                    readBackFailureType,
                    loggedConfigurationId);
                return;
            }

            if (storedReferencesSecret)
            {
                _logger.LogWarning(
                    "Mail configuration {Operation} reported a failure but the configuration was written; its new secret is kept. Configuration {ConfigurationId}.",
                    operation,
                    loggedConfigurationId);
                return;
            }

            string? retireFailureType = null;
            try
            {
                await definition.DeleteCredentialAsync(credential.Reference, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                retireFailureType = exception.GetType().Name;
            }

            if (retireFailureType is not null)
            {
                // Secret-free on purpose: the configuration id and the operation are enough for an
                // operator to find both sides, and the reference must not reach a log that is
                // shipped off-box. Hence the exception type only: a not-found message carries the id.
                _logger.LogError(
                    "Mail configuration {Operation} failed and its new secret could not be retired ({FailureType}). Reconcile configuration {ConfigurationId}.",
                    operation,
                    retireFailureType,
                    loggedConfigurationId);
            }
        }

        /// <summary>
        /// Puts a retired credential back when the configuration delete that followed it failed.
        /// </summary>
        private async Task RestoreAfterFailedDeleteAsync(
            IMailConfigurationProvider definition,
            MailServerConfiguration config,
            CancellationToken cancellationToken)
        {
            var reference = definition.CredentialReferenceOf(config);
            if (string.IsNullOrEmpty(reference))
            {
                return;
            }

            string? failureType = null;
            try
            {
                await definition.RestoreCredentialAsync(reference, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failureType = exception.GetType().Name;
            }

            if (failureType is not null)
            {
                // The configuration is deliberately left in place for operator repair: it still
                // points at a secret that is now soft-deleted, which is visible and fixable,
                // where deleting it would leave nothing to reconcile against.
                _logger.LogError(
                    "Mail configuration delete failed and its secret could not be restored ({FailureType}). Reconcile configuration {ConfigurationId}.",
                    failureType,
                    LogSafe.Value(config.ItemId));
            }
        }
    }
}
