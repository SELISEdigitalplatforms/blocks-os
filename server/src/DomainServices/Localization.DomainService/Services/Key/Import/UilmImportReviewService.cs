using System.Text.Json;
using Blocks.Genesis;
using DomainService.Storage;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.Import;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;
using StorageDriver;

namespace Localization.DomainService.Services.Import
{
    /// <summary>
    /// The step-wise Localization key import (SPEC20 §6.2–§6.6, #305 §6.3): start a review of a file (analysed in the
    /// background), read its status or the caller's open review, cancel it, page its keys, apply it.
    /// </summary>
    public interface IUilmImportReviewService
    {
        /// <summary>
        /// Checks the request and the file's metadata, replaces the caller's open reviews with a new <c>analysing</c>
        /// one and queues its analysis. Neither downloads nor parses the file; writes no key, module or language.
        /// </summary>
        Task<UilmImportMutationOutcome<UilmImportReviewResponse>> PreviewAsync(UilmImportPreviewRequest? request, CancellationToken cancellationToken = default);

        /// <summary>The caller's review: <c>analysing</c>, <c>ready</c> with the comparison, or <c>failed</c> with its error.</summary>
        Task<UilmImportMutationOutcome<UilmImportReviewResponse>> GetReviewAsync(UilmImportReviewIdRequest? request, CancellationToken cancellationToken = default);

        /// <summary>The caller's newest open review (not applied, not expired), as <see cref="GetReviewAsync"/> answers it.</summary>
        Task<UilmImportMutationOutcome<UilmImportReviewResponse>> GetOpenReviewAsync(CancellationToken cancellationToken = default);

        /// <summary>Deletes the caller's review that is not applied, with its rows.</summary>
        Task<UilmImportMutationOutcome<BaseMutationResponse>> CancelReviewAsync(UilmImportReviewIdRequest? request, CancellationToken cancellationToken = default);

        /// <summary>One page of a ready review's key rows.</summary>
        Task<UilmImportMutationOutcome<UilmImportReviewKeysResponse>> GetReviewKeysAsync(UilmImportReviewKeysRequest? request, CancellationToken cancellationToken = default);

        /// <summary>Re-checks a ready review (owner, file, hash, fingerprint against the project now) and queues its import once.</summary>
        Task<UilmImportMutationOutcome<BaseMutationResponse>> ApplyAsync(UilmImportRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// The refusal of a direct import (no review) of a file whose stored name ends in <c>.xlf</c>: 400
        /// <c>XLF_REVIEW_REQUIRED</c> (spec #416 §6.5). Null for any other file, which is queued as before.
        /// </summary>
        Task<UilmImportMutationOutcome<UilmImportRefusalResponse>?> RefuseDirectImportAsync(string fileId, CancellationToken cancellationToken = default);
    }

    /// <summary>Loads what the analyzer compares a file with: the project's languages, modules and the file's stored keys.</summary>
    internal static class UilmImportProject
    {
        public static async Task<UilmImportAnalysis> AnalyzeAsync(ParsedImportFile file, IKeyRepository keyRepository, ILanguageManagementService languageService)
        {
            var languages = await languageService.GetLanguagesAsync().ConfigureAwait(false) ?? new List<Language>();
            return await AnalyzeAsync(file, keyRepository, languages).ConfigureAwait(false);
        }

        /// <summary>The project's languages, read once for both the parse (<see cref="Cultures"/>) and the analysis.</summary>
        public static async Task<List<Language>> LanguagesAsync(ILanguageManagementService languageService) =>
            await languageService.GetLanguagesAsync().ConfigureAwait(false) ?? new List<Language>();

        /// <summary>The project's language codes, the cultures the parser keeps (spec F1).</summary>
        public static IReadOnlyCollection<string> Cultures(IEnumerable<Language?> languages) =>
            languages.Select(l => l?.LanguageCode).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!).ToList();

        /// <summary>Compares the parsed file with the given project languages, the project's modules and its keys.</summary>
        public static async Task<UilmImportAnalysis> AnalyzeAsync(ParsedImportFile file, IKeyRepository keyRepository, IReadOnlyCollection<Language?> languages)
        {
            var modules = await keyRepository.GetUilmApplications<BlocksLanguageModule>(_ => true).ConfigureAwait(false) ?? new List<BlocksLanguageModule>();
            return await UilmImportAnalyzer.AnalyzeAsync(
                file,
                languages.Select(l => l?.LanguageCode),
                modules,
                async pairs => await keyRepository.GetKeysForImportAsync(pairs).ConfigureAwait(false) ?? new List<BlocksLanguageKey>()).ConfigureAwait(false);
        }

        /// <summary>
        /// What the XLF parser needs for a review's settings: the settings and the project's default language, into
        /// which <c>&lt;source&gt;</c> is imported (A3). Without a default language the review's language takes its
        /// place. Null for a review without XLF settings.
        /// </summary>
        public static async Task<UilmImportXlfOptions?> XlfOptionsAsync(UilmImportXlfSettings? settings, ILanguageManagementService languageService)
        {
            if (settings is null)
            {
                return null;
            }

            var languages = await languageService.GetLanguagesAsync().ConfigureAwait(false) ?? new List<Language>();
            var defaultLanguage = languages.FirstOrDefault(l => l is not null && l.IsDefault && !string.IsNullOrWhiteSpace(l.LanguageCode))?.LanguageCode;
            return new UilmImportXlfOptions { Settings = settings, DefaultLanguage = defaultLanguage ?? settings.Language };
        }
    }

    /// <summary>The analysis timeout rule (#305 §6.2), applied by every read of a review.</summary>
    internal static class UilmImportReviewTimeout
    {
        /// <summary>True when the review is <c>analysing</c> and its analysis timeout has passed.</summary>
        public static bool HasTimedOut(UilmImportReviewDocument review, DateTime now) =>
            review.Status == UilmImportReviewStatus.Analysing && now >= review.CreatedAt.Add(UilmImportLimits.AnalysisTimeout);

        /// <summary>
        /// A review still <c>analysing</c> at <c>CreatedAt + AnalysisTimeout</c> has failed with <c>ANALYSIS_TIMED_OUT</c> at
        /// that moment: stored with a conditional update and, when this call made it, its rows deleted. Returns the review
        /// as it is now (null when it was deleted meanwhile).
        /// </summary>
        public static async Task<UilmImportReviewDocument?> ApplyAsync(UilmImportReviewDocument review, DateTime now, IUilmImportReviewRepository repository, CancellationToken cancellationToken)
        {
            if (!HasTimedOut(review, now))
            {
                return review;
            }

            var failedAt = review.CreatedAt.Add(UilmImportLimits.AnalysisTimeout);
            var expiresAt = failedAt.Add(UilmImportLimits.ReviewLifetime);
            if (!await repository.TryMarkFailedAsync(review.ItemId, UilmImportErrorCodes.AnalysisTimedOut, null, failedAt, expiresAt, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                // Someone else changed it first (failed it, or deleted it): read what it is now.
                return await repository.GetByIdAsync(review.ItemId, cancellationToken).ConfigureAwait(false);
            }

            await repository.DeleteRowsAsync(review.ItemId, cancellationToken).ConfigureAwait(false);
            review.Status = UilmImportReviewStatus.Failed;
            review.ErrorCode = UilmImportErrorCodes.AnalysisTimedOut;
            review.Problems = null;
            review.FailedAt = failedAt;
            review.ExpiresAt = expiresAt;
            return review;
        }
    }

    internal sealed partial class UilmImportReviewService : IUilmImportReviewService
    {
        private const string _fileIdField = "FileId";
        private const string _reviewIdField = "ReviewId";

        private readonly IKeyRepository _keyRepository;
        private readonly ILanguageManagementService _languageService;
        private readonly IUilmImportReviewRepository _reviewRepository;
        private readonly IStorageDriverService _storage;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IKeyManagementService _keyManagementService;
        private readonly ILogger<UilmImportReviewService> _logger;
        private readonly TimeProvider _timeProvider;

        public UilmImportReviewService(
            IKeyRepository keyRepository,
            ILanguageManagementService languageService,
            IUilmImportReviewRepository reviewRepository,
            UilmImportFileAccess fileAccess,
            IKeyManagementService keyManagementService,
            ILogger<UilmImportReviewService> logger,
            TimeProvider? timeProvider = null)
        {
            _keyRepository = keyRepository;
            _languageService = languageService;
            _reviewRepository = reviewRepository;
            ArgumentNullException.ThrowIfNull(fileAccess);
            _storage = fileAccess.Storage;
            _httpClientFactory = fileAccess.HttpClientFactory;
            _keyManagementService = keyManagementService;
            _logger = logger;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImportPreview: review {ReviewId} gave way to the concurrent, later review {LatestReviewId}")]
        private static partial void LogPreviewLostRace(ILogger logger, string reviewId, string latestReviewId);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImportPreview: review {ReviewId} of FileId {FileId} queued for analysis; {Replaced} earlier open reviews replaced")]
        private static partial void LogReviewQueued(ILogger logger, string reviewId, string fileId, int replaced);

        [LoggerMessage(Level = LogLevel.Warning, Message = "UilmImportPreview: FileId {FileId} refused with {Code}")]
        private static partial void LogRefused(ILogger logger, string fileId, string code);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImport: review {ReviewId} refused with {Code}")]
        private static partial void LogApplyRefused(ILogger logger, string reviewId, string code);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImport: review {ReviewId} of FileId {FileId} queued")]
        private static partial void LogApplied(ILogger logger, string reviewId, string fileId);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImportCancelReview: review {ReviewId} cancelled")]
        private static partial void LogCancelled(ILogger logger, string reviewId);

        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;

        private static Dictionary<string, string> Error(string field, string code) => new() { [field] = code };

        private const string _problemsField = "Problems";
        private static readonly JsonSerializerOptions _problemsJson = new(JsonSerializerDefaults.Web);

        /// <summary>
        /// The error fields of a refused file. The problems are the top-level <c>problems</c> array (SPEC20 §6.2) and,
        /// because the console's HTTP client only keeps <c>errors</c>, also <c>errors.Problems</c> as a JSON array string.
        /// </summary>
        private static Dictionary<string, string> FileErrors(string code, IReadOnlyList<UilmImportProblem>? problems)
        {
            var errors = Error(_fileIdField, code);
            if (problems is { Count: > 0 })
            {
                errors[_problemsField] = JsonSerializer.Serialize(problems, _problemsJson);
            }
            return errors;
        }

        private static UilmImportMutationOutcome<UilmImportReviewResponse> PreviewError(int status, string code, IReadOnlyList<UilmImportProblem>? problems = null) =>
            new(status, new UilmImportReviewResponse { IsSuccess = false, Errors = FileErrors(code, problems), Problems = problems is { Count: > 0 } ? problems : null });

        private static UilmImportMutationOutcome<UilmImportReviewResponse> ReviewError(int status, string code) =>
            new(status, new UilmImportReviewResponse { IsSuccess = false, Errors = Error(_reviewIdField, code) });

        private static UilmImportMutationOutcome<BaseMutationResponse> ApplyError(int status, string field, string code) =>
            new(status, new BaseMutationResponse { IsSuccess = false, Errors = Error(field, code) });

        /// <summary>The trimmed file id, or null when it is blank or longer than 128 characters.</summary>
        internal static string? ValidFileId(string? fileId)
        {
            var trimmed = fileId?.Trim();
            return string.IsNullOrEmpty(trimmed) || trimmed.Length > UilmImportLimits.MaxFileIdLength ? null : trimmed;
        }

        /// <summary>The trimmed review id, or null when it is blank.</summary>
        private static string? ValidReviewId(string? reviewId)
        {
            var trimmed = reviewId?.Trim();
            return string.IsNullOrEmpty(trimmed) || trimmed.Length > UilmImportLimits.MaxFileIdLength ? null : trimmed;
        }

        // ---------------------------------------------------------------- preview

        /// <summary>Why a file cannot be previewed (status and error code), or null when it can.</summary>
        private static (int Status, string Code)? FileRefusal(FileResponse? metadata)
        {
            if (metadata is null)
            {
                return (404, UilmImportErrorCodes.FileNotFound);
            }
            if (UilmImportAnalyzer.FormatOf(metadata.Name) is null)
            {
                return (400, UilmImportErrorCodes.UnsupportedFileType);
            }
            if (metadata.SizeInBytes > UilmImportLimits.MaxFileBytes)
            {
                return (413, UilmImportErrorCodes.FileTooLarge);
            }
            return null;
        }

        public async Task<UilmImportMutationOutcome<UilmImportReviewResponse>> PreviewAsync(UilmImportPreviewRequest? request, CancellationToken cancellationToken = default)
        {
            var fileId = ValidFileId(request?.FileId);
            if (fileId is null)
            {
                return PreviewError(400, UilmImportErrorCodes.FileIdRequired);
            }

            var metadata = await UilmImportFileReader.GetMetadataAsync(_storage, fileId, _logger).ConfigureAwait(false);
            if (FileRefusal(metadata) is { } refused)
            {
                LogRefused(_logger, fileId, refused.Code);
                return PreviewError(refused.Status, refused.Code);
            }

            UilmImportXlfSettings? xlf = null;
            if (UilmImportAnalyzer.FormatOf(metadata!.Name) == UilmImportAnalyzer.FormatXlf)
            {
                var (settings, refusal) = await CheckXlfSettingsAsync(request!).ConfigureAwait(false);
                if (refusal is { } xlfRefused)
                {
                    LogRefused(_logger, fileId, xlfRefused.Code);
                    return new(400, new UilmImportReviewResponse { IsSuccess = false, Errors = Error(xlfRefused.Field, xlfRefused.Code) });
                }
                xlf = settings;
            }

            // MongoDB keeps milliseconds. A preview made after another one is always the later one: its CreatedAt is past the
            // caller's newest open review, so the (CreatedAt, ItemId) order only decides between truly concurrent ones (A3).
            var now = UtcNow;
            now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
            var newest = await _reviewRepository.GetNewestOpenAsync(UserId(), cancellationToken).ConfigureAwait(false);
            if (newest is not null && newest.CreatedAt >= now)
            {
                now = newest.CreatedAt.AddMilliseconds(1);
            }
            var review = new UilmImportReviewDocument
            {
                ItemId = Guid.NewGuid().ToString(),
                FileId = fileId,
                FileName = metadata.Name,
                Status = UilmImportReviewStatus.Analysing,
                Format = xlf is null ? string.Empty : UilmImportAnalyzer.FormatXlf,
                XlfLanguage = xlf?.Language,
                XlfModuleId = xlf?.ModuleId,
                XlfNewModuleName = xlf?.NewModuleName,
                ProjectKey = BlocksContext.GetContext()?.TenantId,
                CreatedBy = UserId(),
                CreatedAt = now,
                // Long enough to time out and then stay open as failed for the review lifetime.
                ExpiresAt = now.Add(UilmImportLimits.AnalysisTimeout).Add(UilmImportLimits.ReviewLifetime),
            };

            // Insert first, then remove the earlier ones: of two racing previews the later one stays (A3).
            await _reviewRepository.CreateAsync(review, cancellationToken).ConfigureAwait(false);
            var replaced = await _reviewRepository.DeleteEarlierOpenReviewsAsync(review, cancellationToken).ConfigureAwait(false);
            var latest = await _reviewRepository.GetNewestOpenAsync(review.CreatedBy, cancellationToken).ConfigureAwait(false);
            if (latest is not null && !string.Equals(latest.ItemId, review.ItemId, StringComparison.Ordinal))
            {
                // A concurrent preview is the later one and missed this review: this one gives way, and the open review is answered (A3).
                await _reviewRepository.DeleteOpenAsync(review.ItemId, review.CreatedBy, CancellationToken.None).ConfigureAwait(false);
                LogPreviewLostRace(_logger, review.ItemId, latest.ItemId);
                return new(200, ToResponse(latest));
            }
            try
            {
                await _keyManagementService.SendUilmImportAnalysisEvent(new UilmImportAnalysisEvent
                {
                    ReviewId = review.ItemId,
                    FileId = fileId,
                    ProjectKey = review.ProjectKey,
                    CreatedBy = review.CreatedBy,
                    XlfLanguage = review.XlfLanguage,
                    XlfModuleId = review.XlfModuleId,
                    XlfNewModuleName = review.XlfNewModuleName,
                }).ConfigureAwait(false);
            }
            catch
            {
                // Without its analysis the review would only time out: remove it, and let the caller retry.
                await _reviewRepository.DeleteOpenAsync(review.ItemId, review.CreatedBy, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            LogReviewQueued(_logger, review.ItemId, fileId, replaced);
            return new(200, ToResponse(review));
        }

        private const string _xlfLanguageField = "XlfLanguage";
        private const string _xlfModuleField = "XlfModule";

        /// <summary>
        /// The XLF settings of a preview (spec #416 §6.1), checked before any review exists: the language must be a
        /// project language (stored in the project's spelling); exactly one of an existing module of the tenant's project
        /// and a new module name of 1 to 50 characters after trimming. Otherwise the refused field and code.
        /// </summary>
        private async Task<(UilmImportXlfSettings? Settings, (string Field, string Code)? Refusal)> CheckXlfSettingsAsync(UilmImportPreviewRequest request)
        {
            var code = request.XlfLanguage?.Trim();
            if (string.IsNullOrEmpty(code))
            {
                return (null, (_xlfLanguageField, UilmImportErrorCodes.XlfLanguageRequired));
            }

            var languages = await _languageService.GetLanguagesAsync().ConfigureAwait(false) ?? new List<Language>();
            var language = languages
                .Select(l => l?.LanguageCode)
                .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && string.Equals(c.Trim(), code, StringComparison.OrdinalIgnoreCase));
            if (language is null)
            {
                return (null, (_xlfLanguageField, UilmImportErrorCodes.XlfLanguageUnknown));
            }

            var moduleId = request.XlfModuleId?.Trim();
            var hasModuleId = !string.IsNullOrEmpty(moduleId);
            var newModuleName = request.XlfNewModuleName?.Trim();
            if (hasModuleId && request.XlfNewModuleName is not null)
            {
                return (null, (_xlfModuleField, UilmImportErrorCodes.InvalidRequest));
            }
            if (!hasModuleId && request.XlfNewModuleName is null)
            {
                return (null, (_xlfModuleField, UilmImportErrorCodes.XlfModuleRequired));
            }
            if (!hasModuleId)
            {
                return string.IsNullOrEmpty(newModuleName) || newModuleName.Length > UilmImportLimits.MaxModuleNameLength
                    ? (null, (_xlfModuleField, UilmImportErrorCodes.InvalidRequest))
                    : (new UilmImportXlfSettings { Language = language.Trim(), NewModuleName = newModuleName }, null);
            }

            var modules = await _keyRepository.GetUilmApplications<BlocksLanguageModule>(m => m.ItemId == moduleId).ConfigureAwait(false);
            return modules?.Any(m => m is not null && string.Equals(m.ItemId, moduleId, StringComparison.Ordinal)) == true
                ? (new UilmImportXlfSettings { Language = language.Trim(), ModuleId = moduleId }, null)
                : (null, (_xlfModuleField, UilmImportErrorCodes.XlfModuleNotFound));
        }

        // ---------------------------------------------------------------- status, open review, cancel

        /// <summary>The answer for a review: its status, plus the comparison when ready or the error when failed.</summary>
        internal static UilmImportReviewResponse ToResponse(UilmImportReviewDocument review)
        {
            var status = review.EffectiveStatus;
            var response = new UilmImportReviewResponse
            {
                IsSuccess = true,
                Errors = new Dictionary<string, string>(),
                ReviewId = review.ItemId,
                Status = status,
                FileId = review.FileId,
                FileName = review.FileName,
                CreatedAt = review.CreatedAt,
            };

            if (review.XlfSettings is { } xlf)
            {
                // In every status: the console shows them on the review and keeps them on a failed one (H16, C18).
                response.Format = UilmImportAnalyzer.FormatXlf;
                response.XlfLanguage = xlf.Language;
                response.XlfModuleId = xlf.ModuleId;
                response.XlfNewModuleName = xlf.NewModuleName;
            }

            if (status == UilmImportReviewStatus.Failed)
            {
                var code = review.ErrorCode ?? UilmImportErrorCodes.ImportFailed;
                var problems = review.Problems is { Count: > 0 } ? review.Problems : null;
                response.ErrorCode = code;
                response.Problems = problems;
                response.Errors = FileErrors(code, problems);
            }
            else if (status == UilmImportReviewStatus.Ready)
            {
                response.ExpiresAt = review.ExpiresAt;
                response.Format = review.Format;
                response.ContentHash = review.ContentHash;
                response.ReviewFingerprint = review.ReviewFingerprint;
                response.Summary = review.Summary;
                response.Modules = review.Modules.Select(m => new UilmImportReviewModule
                {
                    ModuleName = m.ModuleName, ModuleId = m.ModuleId, IsNew = m.IsNew,
                    NewKeys = m.NewKeys, ChangedKeys = m.ChangedKeys, UnchangedKeys = m.UnchangedKeys, BlockedKeys = m.BlockedKeys,
                }).ToList();
                response.Languages = new UilmImportReviewLanguages { Imported = review.ImportedLanguages, Unknown = review.UnknownLanguages };
                response.Warnings = review.Warnings.Select(w => new UilmImportWarning { Code = w.Code, Count = w.Count, Samples = w.Samples }).ToList();
            }

            return response;
        }

        /// <summary>The caller's open review by id after the timeout rule: not applied, not expired; otherwise null.</summary>
        private async Task<UilmImportReviewDocument?> OpenReviewAsync(string reviewId, CancellationToken cancellationToken)
        {
            var review = await _reviewRepository.GetAsync(reviewId, UserId(), cancellationToken).ConfigureAwait(false);
            if (review is null || review.AppliedAt is not null)
            {
                return null;
            }

            review = await UilmImportReviewTimeout.ApplyAsync(review, UtcNow, _reviewRepository, cancellationToken).ConfigureAwait(false);
            return review is null || review.AppliedAt is not null ? null : review;
        }

        public async Task<UilmImportMutationOutcome<UilmImportReviewResponse>> GetReviewAsync(UilmImportReviewIdRequest? request, CancellationToken cancellationToken = default)
        {
            var reviewId = ValidReviewId(request?.ReviewId);
            if (reviewId is null)
            {
                return ReviewError(400, UilmImportErrorCodes.InvalidRequest);
            }

            var review = await OpenReviewAsync(reviewId, cancellationToken).ConfigureAwait(false);
            return review is null
                ? ReviewError(404, UilmImportErrorCodes.ReviewNotFound)
                : new(200, ToResponse(review));
        }

        public async Task<UilmImportMutationOutcome<UilmImportReviewResponse>> GetOpenReviewAsync(CancellationToken cancellationToken = default)
        {
            var review = await _reviewRepository.GetNewestOpenAsync(UserId(), cancellationToken).ConfigureAwait(false);
            if (review is not null)
            {
                review = await UilmImportReviewTimeout.ApplyAsync(review, UtcNow, _reviewRepository, cancellationToken).ConfigureAwait(false);
            }

            return review is null || review.AppliedAt is not null
                ? ReviewError(404, UilmImportErrorCodes.ReviewNotFound)
                : new(200, ToResponse(review));
        }

        public async Task<UilmImportMutationOutcome<BaseMutationResponse>> CancelReviewAsync(UilmImportReviewIdRequest? request, CancellationToken cancellationToken = default)
        {
            var reviewId = ValidReviewId(request?.ReviewId);
            if (reviewId is null)
            {
                return ApplyError(400, _reviewIdField, UilmImportErrorCodes.InvalidRequest);
            }

            // No timeout rule here: a cancelled review is deleted whatever its status.
            var deleted = await _reviewRepository.DeleteOpenAsync(reviewId, UserId(), cancellationToken).ConfigureAwait(false);
            if (deleted is null)
            {
                return ApplyError(404, _reviewIdField, UilmImportErrorCodes.ReviewNotFound);
            }
            if (deleted is false)
            {
                return ApplyError(409, _reviewIdField, UilmImportErrorCodes.ReviewAlreadyApplied);
            }

            LogCancelled(_logger, reviewId);
            return new(200, new BaseMutationResponse { IsSuccess = true, Errors = new Dictionary<string, string>() });
        }

        // ---------------------------------------------------------------- review keys

        private static Dictionary<string, string> ValidateReviewKeysRequest(UilmImportReviewKeysRequest? request)
        {
            var errors = new Dictionary<string, string>();
            if (request is null)
            {
                errors[_reviewIdField] = UilmImportErrorCodes.InvalidRequest;
                return errors;
            }

            if (string.IsNullOrWhiteSpace(request.ReviewId)) errors[_reviewIdField] = UilmImportErrorCodes.InvalidRequest;
            if (request.Page < 1) errors["Page"] = UilmImportErrorCodes.InvalidRequest;
            if (request.PageSize < 1 || request.PageSize > UilmImportLimits.MaxReviewPageSize) errors["PageSize"] = UilmImportErrorCodes.InvalidRequest;
            if (!string.IsNullOrEmpty(request.Status) && !UilmImportKeyStatus.All.Contains(request.Status, StringComparer.Ordinal)) errors["Status"] = UilmImportErrorCodes.InvalidRequest;
            if (request.Search?.Length > UilmImportLimits.MaxReviewSearchLength) errors["Search"] = UilmImportErrorCodes.InvalidRequest;
            return errors;
        }

        public async Task<UilmImportMutationOutcome<UilmImportReviewKeysResponse>> GetReviewKeysAsync(UilmImportReviewKeysRequest? request, CancellationToken cancellationToken = default)
        {
            var errors = ValidateReviewKeysRequest(request);
            if (errors.Count > 0)
            {
                return new(400, new UilmImportReviewKeysResponse { IsSuccess = false, Errors = errors });
            }

            var reviewId = request!.ReviewId!.Trim();
            var review = await OpenReviewAsync(reviewId, cancellationToken).ConfigureAwait(false);
            if (review is null || review.EffectiveStatus != UilmImportReviewStatus.Ready)
            {
                return new(404, new UilmImportReviewKeysResponse { IsSuccess = false, Errors = Error(_reviewIdField, UilmImportErrorCodes.ReviewNotFound) });
            }

            var search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim();
            var (total, rows) = await _reviewRepository.GetRowsAsync(reviewId, review.AnalysisRunId, request.Status, request.ModuleName, search, request.Page, request.PageSize, cancellationToken).ConfigureAwait(false);

            return new(200, new UilmImportReviewKeysResponse
            {
                IsSuccess = true,
                Errors = new Dictionary<string, string>(),
                TotalCount = total,
                Page = request.Page,
                PageSize = request.PageSize,
                Keys = rows.Select(r => new UilmImportReviewKey
                {
                    RowIndex = r.RowIndex,
                    ModuleName = r.ModuleName,
                    KeyName = r.KeyName,
                    Status = r.Status,
                    ReasonCode = r.ReasonCode,
                    Changes = r.Changes.Select(c => new UilmImportKeyChange { Culture = c.Culture, Current = c.Current, Incoming = c.Incoming }).ToList(),
                }).ToList(),
            });
        }

        // ---------------------------------------------------------------- apply

        public async Task<UilmImportMutationOutcome<BaseMutationResponse>> ApplyAsync(UilmImportRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var fileId = ValidFileId(request.FileId);
            if (fileId is null)
            {
                return ApplyError(400, _fileIdField, UilmImportErrorCodes.FileIdRequired);
            }

            var reviewId = request.ReviewId?.Trim() ?? string.Empty;
            var (outcome, applied) = await CheckAsync(request, reviewId, fileId, cancellationToken).ConfigureAwait(false);
            if (outcome is not null)
            {
                var code = outcome.Response.Errors?.Values.FirstOrDefault() ?? string.Empty;
                LogApplyRefused(_logger, reviewId, code);
                return outcome;
            }

            try
            {
                await _keyManagementService.SendUilmImportEvent(new UilmImportRequest
                {
                    FileId = fileId,
                    MessageCoRelationId = request.MessageCoRelationId,
                    ReviewId = reviewId,
                    ContentHash = request.ContentHash,
                }).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // any send failure is compensated and answered with QUEUE_FAILED (spec F3); never the exception text.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return await CompensateQueueFailureAsync(ex, reviewId, fileId, applied).ConfigureAwait(false);
            }

            LogApplied(_logger, reviewId, fileId);
            return new(200, new BaseMutationResponse { IsSuccess = true });
        }

        /// <summary>
        /// The import could not be queued after the review was marked applied: the mark is undone (only if it is still this
        /// request's), so the same apply can be sent again, and the caller gets 503 <c>QUEUE_FAILED</c>. If the message was
        /// delivered anyway, the worker finds the review not applied and writes nothing; if it read it first and wrote, the
        /// re-apply fails its fingerprint check. So one review never writes a key twice.
        /// </summary>
        private async Task<UilmImportMutationOutcome<BaseMutationResponse>> CompensateQueueFailureAsync(Exception exception, string reviewId, string fileId, AppliedMark applied)
        {
            LogQueueFailed(_logger, exception, reviewId, fileId);
            var cleared = false;
            try
            {
                cleared = await _reviewRepository.TryClearAppliedAsync(reviewId, applied.CreatedBy, applied.AppliedAt, applied.RestoreExpiresAt, CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // a failed compensation is logged; the answer stays QUEUE_FAILED.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogClearAppliedFailed(_logger, ex, reviewId);
            }
            if (!cleared)
            {
                LogStaysApplied(_logger, reviewId);
            }

            return new(503, new BaseMutationResponse { IsSuccess = false, Errors = Error(_reviewIdField, UilmImportErrorCodes.QueueFailed) });
        }

        /// <summary>What <see cref="CheckAsync"/> stored when it marked the review applied, to undo it exactly.</summary>
        private readonly record struct AppliedMark(string CreatedBy, DateTime AppliedAt, DateTime RestoreExpiresAt);

        [LoggerMessage(Level = LogLevel.Error, Message = "UilmImportApply: the import of review {ReviewId} (FileId {FileId}) could not be queued")]
        private static partial void LogQueueFailed(ILogger logger, Exception exception, string reviewId, string fileId);

        [LoggerMessage(Level = LogLevel.Error, Message = "UilmImportApply: the applied mark of review {ReviewId} could not be cleared")]
        private static partial void LogClearAppliedFailed(ILogger logger, Exception exception, string reviewId);

        [LoggerMessage(Level = LogLevel.Error, Message = "UilmImportApply: review {ReviewId} stays applied without a queued import")]
        private static partial void LogStaysApplied(ILogger logger, string reviewId);

        public async Task<UilmImportMutationOutcome<UilmImportRefusalResponse>?> RefuseDirectImportAsync(string fileId, CancellationToken cancellationToken = default)
        {
            var metadata = await UilmImportFileReader.GetMetadataAsync(_storage, fileId, _logger).ConfigureAwait(false);
            if (UilmImportAnalyzer.FormatOf(metadata?.Name) != UilmImportAnalyzer.FormatXlf)
            {
                return null;
            }

            LogRefused(_logger, fileId, UilmImportErrorCodes.XlfReviewRequired);
            return new(400, new UilmImportRefusalResponse
            {
                IsSuccess = false,
                Errors = Error(_fileIdField, UilmImportErrorCodes.XlfReviewRequired),
                Message = UilmImportErrorCodes.XlfReviewRequiredMessage,
            });
        }

        /// <summary>#305 §6.5, in order: null when the review can be queued, otherwise the refusal. Downloads nothing.</summary>
        private async Task<(UilmImportMutationOutcome<BaseMutationResponse>? Outcome, AppliedMark Applied)> CheckAsync(UilmImportRequest request, string reviewId, string fileId, CancellationToken cancellationToken)
        {
            var outcome = await CheckReviewAsync(request, reviewId, fileId, cancellationToken).ConfigureAwait(false);
            if (outcome.Outcome is not null || outcome.Review is null)
            {
                return (outcome.Outcome, default);
            }

            // Only one request applies a review; the other is told it is already applied. The values are kept so a failed
            // queue send can undo exactly this mark.
            var userId = UserId();
            var appliedAt = UtcNow;
            if (!await _reviewRepository.MarkAppliedAsync(reviewId, userId, appliedAt, cancellationToken).ConfigureAwait(false))
            {
                return (ApplyError(409, _reviewIdField, UilmImportErrorCodes.ReviewAlreadyApplied), default);
            }

            return (null, new AppliedMark(userId, appliedAt, outcome.Review.ExpiresAt));
        }

        /// <summary>The checks before the review is marked applied: a refusal, or the review that passed them.</summary>
        private async Task<(UilmImportMutationOutcome<BaseMutationResponse>? Outcome, UilmImportReviewDocument? Review)> CheckReviewAsync(UilmImportRequest request, string reviewId, string fileId, CancellationToken cancellationToken)
        {
            var userId = UserId();
            var review = reviewId.Length == 0 ? null : await _reviewRepository.GetAsync(reviewId, userId, cancellationToken).ConfigureAwait(false);
            if (review is not null)
            {
                review = await UilmImportReviewTimeout.ApplyAsync(review, UtcNow, _reviewRepository, cancellationToken).ConfigureAwait(false);
            }
            if (review is null)
            {
                return (ApplyError(400, _reviewIdField, UilmImportErrorCodes.ReviewNotFound), null);
            }
            // An analysing or failed review has no hash or fingerprint to apply yet (A8).
            if (review.EffectiveStatus != UilmImportReviewStatus.Ready)
            {
                return (ApplyError(400, _reviewIdField, UilmImportErrorCodes.ReviewMismatch), null);
            }
            if (!string.Equals(review.FileId, fileId, StringComparison.Ordinal))
            {
                return (ApplyError(400, _fileIdField, UilmImportErrorCodes.ReviewFileMismatch), null);
            }
            if (review.AppliedAt is not null)
            {
                return (ApplyError(409, _reviewIdField, UilmImportErrorCodes.ReviewAlreadyApplied), null);
            }
            if (!string.Equals(review.ContentHash, request.ContentHash, StringComparison.Ordinal)
                || !string.Equals(review.ReviewFingerprint, request.ReviewFingerprint, StringComparison.Ordinal))
            {
                return (ApplyError(400, _reviewIdField, UilmImportErrorCodes.ReviewMismatch), null);
            }

            var changed = review.HasStoredRows
                ? await KeysChangedAsync(review, cancellationToken).ConfigureAwait(false)
                : await FileOrKeysChangedAsync(review, fileId, cancellationToken).ConfigureAwait(false);
            if (changed is not null)
            {
                return (changed, null);
            }

            if (review.Summary.NewKeys + review.Summary.ChangedKeys == 0)
            {
                return (ApplyError(400, _reviewIdField, UilmImportErrorCodes.NothingToImport), null);
            }

            return (null, review);
        }

        /// <summary>The fingerprint recomputed from the stored rows and the project now (§6.6); 409 when it differs.</summary>
        private async Task<UilmImportMutationOutcome<BaseMutationResponse>?> KeysChangedAsync(UilmImportReviewDocument review, CancellationToken cancellationToken)
        {
            var fingerprint = await UilmImportFingerprint.RecomputeAsync(review, _reviewRepository, _keyRepository, _languageService, cancellationToken).ConfigureAwait(false);
            return string.Equals(fingerprint, review.ReviewFingerprint, StringComparison.Ordinal)
                ? null
                : ApplyError(409, _reviewIdField, UilmImportErrorCodes.KeysChangedAfterReview);
        }

        /// <summary>
        /// A review stored before the background analysis has no rows to recompute from: it is checked as before (A6),
        /// by reading the file again (the same bytes, then the same project state).
        /// </summary>
        private async Task<UilmImportMutationOutcome<BaseMutationResponse>?> FileOrKeysChangedAsync(UilmImportReviewDocument review, string fileId, CancellationToken cancellationToken)
        {
            var metadata = await UilmImportFileReader.GetMetadataAsync(_storage, fileId, _logger).ConfigureAwait(false);
            if (metadata is null)
            {
                return ApplyError(404, _fileIdField, UilmImportErrorCodes.FileNotFound);
            }

            var languages = await UilmImportProject.LanguagesAsync(_languageService).ConfigureAwait(false);
            var read = await UilmImportFileReader.ReadAsync(
                _httpClientFactory, metadata, _logger, cancellationToken: cancellationToken, projectCultures: UilmImportProject.Cultures(languages)).ConfigureAwait(false);
            if (read.ErrorCode is UilmImportErrorCodes.FileDownloadFailed)
            {
                return ApplyError(read.StatusCode, _fileIdField, read.ErrorCode);
            }
            if (read.ErrorCode is not null || !string.Equals(read.Hash, review.ContentHash, StringComparison.Ordinal))
            {
                return ApplyError(409, _reviewIdField, UilmImportErrorCodes.FileChanged);
            }

            var analysis = await UilmImportProject.AnalyzeAsync(read.Parsed!, _keyRepository, languages).ConfigureAwait(false);
            return string.Equals(analysis.Fingerprint, review.ReviewFingerprint, StringComparison.Ordinal)
                ? null
                : ApplyError(409, _reviewIdField, UilmImportErrorCodes.KeysChangedAfterReview);
        }
    }
}
