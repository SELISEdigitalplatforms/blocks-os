using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Utilities;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Keeps each tenant's language list consistent: one row per language (by code and by name, case-insensitive)
    /// and exactly one default language. The default only moves through <see cref="SetDefaultLanguage"/> or a save
    /// that asks for it, and it can be neither deleted nor switched off.
    /// </summary>
    public partial class LanguageManagementService : ILanguageManagementService
    {
        private readonly IValidator<Language> _validator;
        private readonly ILogger<LanguageManagementService> _logger;
        private readonly ILanguageRepository _languageRepository;
        private readonly IActionPublisher _actionPublisher;
        private readonly IUilmPublishedFileCleaner? _publishedFileCleaner;

        private const string LanguageChangedAction = "localization.language.changed";

        public const string CodeExistsMessage = "Language code already exists.";
        public const string NameExistsMessage = "Language name already exists.";
        public const string CodeChangeMessage = "A language's code cannot be changed. Add a new language instead.";
        public const string UnsetDefaultMessage = "This is the default language. Set another language as default first.";
        public const string ConcurrentSaveMessage = "The language was changed at the same time. Reload and try again.";
        public const string SavedButDefaultChangedMessage = "The language was saved, but the default language changed at the same time. Set the default again.";
        public const string UnexpectedErrorMessage = "Could not save the language.";
        public const string NotFoundMessage = "language not found";
        public const string DeleteDefaultMessage = "The default language cannot be deleted. Set another language as default first.";
        public const string DefaultConflictMessage = "The default language was changed at the same time. Reload and try again.";

        private const string _languageNameErrorKey = "languageName";

        private static string CurrentTenantId => BlocksContext.GetContext()?.TenantId
            ?? throw new InvalidOperationException("A tenant context is required to save a language.");

        private enum MakeDefaultResult { Done, NotFound, Conflict }

        public LanguageManagementService(IValidator<Language> validator,
                                        ILogger<LanguageManagementService> logger,
                                        ILanguageRepository languageRepository,
                                        IActionPublisher actionPublisher,
                                        IUilmPublishedFileCleaner? publishedFileCleaner = null)
        {
            _validator = validator;
            _logger = logger;
            _languageRepository = languageRepository;
            _actionPublisher = actionPublisher;
            _publishedFileCleaner = publishedFileCleaner;
        }

        public async Task<ApiResponse> SaveLanguageAsync(Language language)
        {
            var validationResult = await _validator.ValidateAsync(language);

            if (!validationResult.IsValid)
                return Failure(validationResult.Errors);

            BlocksLanguage saved;
            bool isNew;
            bool movedDefault = false;
            ValidationFailure? defaultFailure = null;
            try
            {
                await _languageRepository.EnsureIndexesAsync();

                var target = await FindTargetAsync(language);

                var failure = await FindConflictAsync(language, target?.ItemId)
                              ?? CheckChangeOfExisting(language, target);
                if (failure != null)
                    return Failure(failure);

                var outcome = target == null
                    ? await InsertAsync(language)
                    : await UpdateAsync(target, language);
                if (outcome.Failure != null)
                    return Failure(outcome.Failure);

                saved = outcome.Saved!;
                isNew = outcome.IsNew;

                var defaultRequested = language.IsDefault && !saved.IsDefault;
                var firstLanguage = isNew && !outcome.TenantHadLanguages;
                if (defaultRequested || firstLanguage)
                {
                    try
                    {
                        movedDefault = await MakeDefaultAsync(saved.ItemId) == MakeDefaultResult.Done;
                    }
                    catch (Exception ex)
                    {
                        // The language itself is stored; only the default change failed.
                        if (defaultRequested)
                            _logger.LogError(ex, "Language saved, but making it the default failed");
                        else
                            _logger.LogWarning(ex, "First language saved, but making it the default failed");
                    }

                    // A first language that lost the race to another default is fine: the tenant has one.
                    if (!movedDefault && defaultRequested)
                        defaultFailure = new ValidationFailure(nameof(Language.IsDefault), SavedButDefaultChangedMessage);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while saving a language");
                return new ApiResponse(UnexpectedErrorMessage);
            }

            if (isNew)
                await PublishLanguageChangedAsync(saved.LanguageCode, "added");

            if (movedDefault)
                await PublishLanguageChangedAsync(saved.LanguageCode, "default");

            return defaultFailure == null ? new ApiResponse() : Failure(defaultFailure);
        }

        public async Task<List<Language>> GetLanguagesAsync()
        {
            return await _languageRepository.GetAllLanguagesAsync();
        }

        public async Task<List<Language>> GetLanguagesAsync(string ProjectKey)
        {
            return await _languageRepository.GetAllLanguagesAsync(ProjectKey);
        }

        public async Task<BaseMutationResponse> DeleteAsync(DeleteLanguageRequest request)
        {
            _logger.LogInformation("Deleting language start");

            string languageCode;
            DateTime publishedBefore;
            try
            {
                await _languageRepository.EnsureIndexesAsync();

                var language = await _languageRepository.GetLanguageByNameAsync(request.LanguageName);
                if (language == null)
                {
                    _logger.LogInformation("Deleting language end -- language not found");
                    return Error(NotFoundMessage);
                }

                if (language.IsDefault)
                {
                    _logger.LogInformation("Deleting language end -- refused, it is the default language");
                    return Error(DeleteDefaultMessage);
                }

                languageCode = language.LanguageCode;
                // Files published from now on (the same code added again and published) are kept.
                publishedBefore = DateTime.UtcNow;
                if (!await _languageRepository.DeleteNonDefaultAsync(language.ItemId))
                {
                    // Deleted or made the default between the read and the delete.
                    var current = await _languageRepository.GetLanguageByIdAsync(language.ItemId);
                    _logger.LogInformation("Deleting language end -- changed concurrently");
                    return Error(current == null ? NotFoundMessage : DeleteDefaultMessage);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while deleting a language");
                return Error(UnexpectedErrorMessage);
            }

            _logger.LogInformation("Deleting language end -- Success");
            await RemovePublishedFilesAsync(languageCode, publishedBefore).ConfigureAwait(false);
            await PublishLanguageChangedAsync(languageCode, "removed");
            return new BaseMutationResponse { IsSuccess = true };
        }

        /// <summary>
        /// Removes the deleted language's published files in every module and retires their Storage files. The keys'
        /// stored translations in that culture are kept. A failure is logged: the language is already deleted, and the
        /// next publish of each module removes the files of languages that are no longer configured.
        /// </summary>
        private async Task RemovePublishedFilesAsync(string languageCode, DateTime publishedBefore)
        {
            if (_publishedFileCleaner == null) return;
            try
            {
                await _publishedFileCleaner.RemoveLanguageAsync(languageCode, publishedBefore).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // the language is already deleted; the next publish of each module repairs a missed cleanup (C2).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPublishedFilesNotRemoved(ex, LogSafe.Value(languageCode));
            }
        }

        [LoggerMessage(Level = LogLevel.Error, Message = "Language {LanguageCode} was deleted, but its published files were not removed")]
        private partial void LogPublishedFilesNotRemoved(Exception exception, string? languageCode);

        public async Task<BaseMutationResponse> SetDefaultLanguage(SetDefaultLanguageRequest request)
        {
            _logger.LogInformation("Default language set start");

            BlocksLanguage language;
            try
            {
                await _languageRepository.EnsureIndexesAsync();

                language = await _languageRepository.GetLanguageByNameAsync(request.LanguageName);
                if (language == null)
                {
                    _logger.LogInformation("Default language set end -- language not found");
                    return Error(NotFoundMessage);
                }

                if (language.IsDefault)
                {
                    // Already the default: only repair stray extra defaults left by older versions.
                    await _languageRepository.ClearDefaultExceptAsync(language.ItemId);
                    _logger.LogInformation("Default language set end -- already the default");
                    return new BaseMutationResponse { IsSuccess = true };
                }

                switch (await MakeDefaultAsync(language.ItemId))
                {
                    case MakeDefaultResult.NotFound:
                        _logger.LogInformation("Default language set end -- language not found");
                        return Error(NotFoundMessage);
                    case MakeDefaultResult.Conflict:
                        _logger.LogInformation("Default language set end -- another language became the default concurrently");
                        return Error(DefaultConflictMessage);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while setting the default language");
                return Error(UnexpectedErrorMessage);
            }

            _logger.LogInformation("Default language set end -- Success");
            await PublishLanguageChangedAsync(language.LanguageCode, "default");
            return new BaseMutationResponse { IsSuccess = true };
        }

        /// <summary>By ItemId when given and found, otherwise by exact name; null for a new language.</summary>
        private async Task<BlocksLanguage?> FindTargetAsync(Language language)
        {
            if (!string.IsNullOrWhiteSpace(language.ItemId))
            {
                var byId = await _languageRepository.GetLanguageByIdAsync(language.ItemId);
                if (byId != null)
                    return byId;
            }

            return await _languageRepository.GetLanguageByNameAsync(language.LanguageName);
        }

        /// <summary>A code or name already used by another language of the tenant (case-insensitive).</summary>
        private async Task<ValidationFailure?> FindConflictAsync(Language language, string? targetId)
        {
            if (await _languageRepository.CodeExistsAsync(language.LanguageCode, targetId))
                return new ValidationFailure(nameof(Language.LanguageCode), CodeExistsMessage);

            if (await _languageRepository.NameExistsAsync(language.LanguageName, targetId))
                return new ValidationFailure(nameof(Language.LanguageName), NameExistsMessage);

            return null;
        }

        private static ValidationFailure? CheckChangeOfExisting(Language language, BlocksLanguage? target)
        {
            if (target == null)
                return null;

            if (!string.Equals(target.LanguageCode, language.LanguageCode, StringComparison.OrdinalIgnoreCase))
                return new ValidationFailure(nameof(Language.LanguageCode), CodeChangeMessage);

            if (target.IsDefault && !language.IsDefault)
                return new ValidationFailure(nameof(Language.IsDefault), UnsetDefaultMessage);

            return null;
        }

        private sealed record WriteOutcome(BlocksLanguage? Saved, bool IsNew, bool TenantHadLanguages, ValidationFailure? Failure);

        private async Task<WriteOutcome> InsertAsync(Language language)
        {
            var tenantHadLanguages = await _languageRepository.AnyLanguageAsync();
            var now = DateTime.UtcNow;
            var repoLanguage = new BlocksLanguage
            {
                ItemId = Guid.NewGuid().ToString(),
                LanguageName = language.LanguageName,
                LanguageCode = language.LanguageCode,
                IsDefault = false,
                CreateDate = now,
                LastUpdateDate = now,
                TenantId = CurrentTenantId,
            };

            try
            {
                await _languageRepository.InsertAsync(repoLanguage);
            }
            catch (Exception ex) when (DuplicateKeyRetry.IsDuplicateKey(ex))
            {
                return new WriteOutcome(null, true, tenantHadLanguages, await ConflictAfterDuplicateKeyAsync(language, null));
            }

            return new WriteOutcome(repoLanguage, true, tenantHadLanguages, null);
        }

        private async Task<WriteOutcome> UpdateAsync(BlocksLanguage target, Language language)
        {
            try
            {
                if (!await _languageRepository.UpdateNameAndCodeAsync(target.ItemId, language.LanguageName, language.LanguageCode))
                    return new WriteOutcome(null, false, true, new ValidationFailure(nameof(Language.LanguageName), ConcurrentSaveMessage));
            }
            catch (Exception ex) when (DuplicateKeyRetry.IsDuplicateKey(ex))
            {
                return new WriteOutcome(null, false, true, await ConflictAfterDuplicateKeyAsync(language, target.ItemId));
            }

            target.LanguageName = language.LanguageName;
            target.LanguageCode = language.LanguageCode;
            return new WriteOutcome(target, false, true, null);
        }

        /// <summary>A unique index refused the write: name the conflict a concurrent writer created.</summary>
        private async Task<ValidationFailure> ConflictAfterDuplicateKeyAsync(Language language, string? targetId)
        {
            return await FindConflictAsync(language, targetId)
                   ?? new ValidationFailure(nameof(Language.LanguageName), ConcurrentSaveMessage);
        }

        /// <summary>
        /// Clears every other default, then sets the target. Sequential on purpose: the partial unique index
        /// <c>ux_Language_IsDefault</c> refuses the set when another call made a different language default in between.
        /// </summary>
        private async Task<MakeDefaultResult> MakeDefaultAsync(string targetId)
        {
            var previous = await _languageRepository.GetDefaultLanguageAsync();
            await _languageRepository.ClearDefaultExceptAsync(targetId);

            try
            {
                if (await _languageRepository.SetDefaultAsync(targetId))
                    return MakeDefaultResult.Done;
            }
            catch (Exception ex) when (DuplicateKeyRetry.IsDuplicateKey(ex))
            {
                return MakeDefaultResult.Conflict;
            }
            catch (Exception)
            {
                // Timeout, failover or write concern after the clear: do not leave the tenant without a default.
                try
                {
                    await RestorePreviousDefaultAsync(previous, targetId);
                }
                catch (Exception restoreEx)
                {
                    _logger.LogError(restoreEx, "Could not restore the previous default language after a failed default change");
                }

                throw;
            }

            // The target was deleted meanwhile: give the default back to the language that had it.
            await RestorePreviousDefaultAsync(previous, targetId);
            return MakeDefaultResult.NotFound;
        }

        private async Task RestorePreviousDefaultAsync(BlocksLanguage? previous, string targetId)
        {
            if (previous == null || previous.ItemId == targetId)
                return;

            try
            {
                await _languageRepository.SetDefaultAsync(previous.ItemId);
            }
            catch (Exception ex) when (DuplicateKeyRetry.IsDuplicateKey(ex))
            {
                // Another call already made a language the default.
            }
        }

        private static ApiResponse Failure(ValidationFailure failure) => Failure(new List<ValidationFailure> { failure });

        private static ApiResponse Failure(List<ValidationFailure> failures) =>
            new(failures.FirstOrDefault()?.ErrorMessage ?? UnexpectedErrorMessage, failures);

        private static BaseMutationResponse Error(string message) => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { { _languageNameErrorKey, message } }
        };

        private Task PublishLanguageChangedAsync(string languageCode, string change)
        {
            return _actionPublisher.PublishAsync(LanguageChangedAction, new
            {
                projectKey = BlocksContext.GetContext()?.TenantId ?? string.Empty,
                language = languageCode,
                change
            });
        }
    }
}
