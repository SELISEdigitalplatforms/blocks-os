using System.Text.Json;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.Import;
using Microsoft.Extensions.Logging;
using StorageDriver;

namespace Localization.DomainService.Services.Import
{
    /// <summary>The step-wise Localization key import: review a file, page its keys, apply a review (SPEC20 §6.2–§6.6).</summary>
    public interface IUilmImportReviewService
    {
        /// <summary>Reviews one uploaded file against the project and stores the review. Writes no key, module or language.</summary>
        Task<UilmImportMutationOutcome<UilmImportReviewResponse>> PreviewAsync(UilmImportPreviewRequest? request, CancellationToken cancellationToken = default);

        /// <summary>One page of a review's key rows.</summary>
        Task<UilmImportMutationOutcome<UilmImportReviewKeysResponse>> GetReviewKeysAsync(UilmImportReviewKeysRequest? request, CancellationToken cancellationToken = default);

        /// <summary>Re-checks a review (owner, file, hash, fingerprint) and queues its import once.</summary>
        Task<UilmImportMutationOutcome<BaseMutationResponse>> ApplyAsync(UilmImportRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>Loads what the analyzer compares a file with: the project's languages, modules and the file's stored keys.</summary>
    internal static class UilmImportProject
    {
        public static async Task<UilmImportAnalysis> AnalyzeAsync(ParsedImportFile file, IKeyRepository keyRepository, ILanguageManagementService languageService)
        {
            var languages = await languageService.GetLanguagesAsync().ConfigureAwait(false) ?? new List<Language>();
            var modules = await keyRepository.GetUilmApplications<BlocksLanguageModule>(_ => true).ConfigureAwait(false) ?? new List<BlocksLanguageModule>();
            return await UilmImportAnalyzer.AnalyzeAsync(
                file,
                languages.Select(l => l?.LanguageCode),
                modules,
                async (moduleIds, keyNames) => await keyRepository.GetKeysForImportAsync(moduleIds, keyNames).ConfigureAwait(false) ?? new List<BlocksLanguageKey>()).ConfigureAwait(false);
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

        public UilmImportReviewService(
            IKeyRepository keyRepository,
            ILanguageManagementService languageService,
            IUilmImportReviewRepository reviewRepository,
            IStorageDriverService storage,
            IHttpClientFactory httpClientFactory,
            IKeyManagementService keyManagementService,
            ILogger<UilmImportReviewService> logger)
        {
            _keyRepository = keyRepository;
            _languageService = languageService;
            _reviewRepository = reviewRepository;
            _storage = storage;
            _httpClientFactory = httpClientFactory;
            _keyManagementService = keyManagementService;
            _logger = logger;
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImportPreview: review {ReviewId} of FileId {FileId}: {TotalKeys} keys, {NewKeys} new, {ChangedKeys} changed, {BlockedKeys} blocked")]
        private static partial void LogReviewed(ILogger logger, string reviewId, string fileId, int totalKeys, int newKeys, int changedKeys, int blockedKeys);

        [LoggerMessage(Level = LogLevel.Warning, Message = "UilmImportPreview: FileId {FileId} refused with {Code}")]
        private static partial void LogRefused(ILogger logger, string fileId, string code);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImport: review {ReviewId} refused with {Code}")]
        private static partial void LogApplyRefused(ILogger logger, string reviewId, string code);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImport: review {ReviewId} of FileId {FileId} queued")]
        private static partial void LogApplied(ILogger logger, string reviewId, string fileId);

        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;

        private static Dictionary<string, string> Error(string field, string code) => new() { [field] = code };

        private const string _problemsField = "Problems";
        private static readonly JsonSerializerOptions _problemsJson = new(JsonSerializerDefaults.Web);

        /// <summary>
        /// A refused preview. The problems are the top-level <c>problems</c> array (SPEC20 §6.2) and, because the console's
        /// HTTP client only keeps <c>errors</c>, also <c>errors.Problems</c> as a JSON array string.
        /// </summary>
        private static UilmImportMutationOutcome<UilmImportReviewResponse> PreviewError(int status, string code, IReadOnlyList<UilmImportProblem>? problems = null)
        {
            var errors = Error(_fileIdField, code);
            if (problems is { Count: > 0 })
            {
                errors[_problemsField] = JsonSerializer.Serialize(problems, _problemsJson);
            }
            return new(status, new UilmImportReviewResponse { IsSuccess = false, Errors = errors, Problems = problems is { Count: > 0 } ? problems : null });
        }

        private static UilmImportMutationOutcome<BaseMutationResponse> ApplyError(int status, string field, string code) =>
            new(status, new BaseMutationResponse { IsSuccess = false, Errors = Error(field, code) });

        /// <summary>The trimmed file id, or null when it is blank or longer than 128 characters.</summary>
        internal static string? ValidFileId(string? fileId)
        {
            var trimmed = fileId?.Trim();
            return string.IsNullOrEmpty(trimmed) || trimmed.Length > UilmImportLimits.MaxFileIdLength ? null : trimmed;
        }

        /// <summary>Reads and parses the file: the parsed file and its hash, or the refusal.</summary>
        private async Task<(ParsedImportFile? File, string? Hash, string? FileName, int Status, string? Code, IReadOnlyList<UilmImportProblem>? Problems)> ReadAsync(string fileId)
        {
            var metadata = await UilmImportFileReader.GetMetadataAsync(_storage, fileId, _logger).ConfigureAwait(false);
            if (metadata is null)
            {
                return (null, null, null, 404, UilmImportErrorCodes.FileNotFound, null);
            }

            if (UilmImportAnalyzer.FormatOf(metadata.Name) is null)
            {
                return (null, null, metadata.Name, 400, UilmImportErrorCodes.UnsupportedFileType, null);
            }

            var download = await UilmImportFileReader.DownloadAsync(_httpClientFactory, metadata, _logger).ConfigureAwait(false);
            if (download.ErrorCode is not null)
            {
                return (null, null, metadata.Name, download.StatusCode, download.ErrorCode, null);
            }

            try
            {
                var parsed = UilmImportAnalyzer.Parse(download.Bytes!, metadata.Name);
                return (parsed, UilmImportAnalyzer.Hash(download.Bytes!), metadata.Name, 200, null, null);
            }
            catch (UilmImportException ex)
            {
                return (null, null, metadata.Name, ex.StatusCode, ex.Code, ex.Problems);
            }
        }

        public async Task<UilmImportMutationOutcome<UilmImportReviewResponse>> PreviewAsync(UilmImportPreviewRequest? request, CancellationToken cancellationToken = default)
        {
            var fileId = ValidFileId(request?.FileId);
            if (fileId is null)
            {
                return PreviewError(400, UilmImportErrorCodes.FileIdRequired);
            }

            var read = await ReadAsync(fileId).ConfigureAwait(false);
            if (read.Code is not null)
            {
                LogRefused(_logger, fileId, read.Code);
                return PreviewError(read.Status, read.Code, read.Problems);
            }

            var analysis = await UilmImportProject.AnalyzeAsync(read.File!, _keyRepository, _languageService).ConfigureAwait(false);

            var now = DateTime.UtcNow;
            var reviewId = Guid.NewGuid().ToString();
            var expiresAt = now.Add(UilmImportLimits.ReviewLifetime);
            var review = new UilmImportReviewDocument
            {
                ItemId = reviewId,
                FileId = fileId,
                FileName = read.FileName,
                Format = analysis.Format,
                ContentHash = read.Hash!,
                ReviewFingerprint = analysis.Fingerprint,
                Summary = analysis.Summary,
                Modules = analysis.Modules.Select(m => new UilmImportReviewModuleDocument
                {
                    ModuleName = m.ModuleName, ModuleId = m.ModuleId, IsNew = m.IsNew,
                    NewKeys = m.NewKeys, ChangedKeys = m.ChangedKeys, UnchangedKeys = m.UnchangedKeys, BlockedKeys = m.BlockedKeys,
                }).ToList(),
                ImportedLanguages = analysis.Languages.Imported.ToList(),
                UnknownLanguages = analysis.Languages.Unknown.ToList(),
                Warnings = analysis.Warnings.Select(w => new UilmImportWarningDocument { Code = w.Code, Count = w.Count, Samples = w.Samples.ToList() }).ToList(),
                CreatedBy = UserId(),
                CreatedAt = now,
                ExpiresAt = expiresAt,
            };
            var rows = analysis.Rows.Select(r => new UilmImportReviewKeyDocument
            {
                ReviewId = reviewId,
                RowIndex = r.Row.RowIndex,
                ModuleName = r.Row.ModuleName,
                ModuleId = r.ModuleId,
                KeyName = r.Row.KeyName,
                ExistingItemId = r.ExistingItemId,
                ExistingLastUpdateDate = r.ExistingLastUpdateDate,
                Status = r.Row.Status,
                ReasonCode = r.Row.ReasonCode,
                Changes = r.Row.Changes.Select(c => new UilmImportKeyChangeDocument { Culture = c.Culture, Current = c.Current, Incoming = c.Incoming }).ToList(),
                ExpiresAt = expiresAt,
            }).ToList();

            await _reviewRepository.SaveAsync(review, rows, cancellationToken).ConfigureAwait(false);
            LogReviewed(_logger, reviewId, fileId, analysis.Summary.TotalKeys, analysis.Summary.NewKeys, analysis.Summary.ChangedKeys, analysis.Summary.BlockedKeys);

            return new UilmImportMutationOutcome<UilmImportReviewResponse>(200, new UilmImportReviewResponse
            {
                IsSuccess = true,
                Errors = new Dictionary<string, string>(),
                ReviewId = reviewId,
                ExpiresAt = expiresAt,
                FileName = read.FileName,
                Format = analysis.Format,
                ContentHash = read.Hash,
                ReviewFingerprint = analysis.Fingerprint,
                Summary = analysis.Summary,
                Modules = analysis.Modules,
                Languages = analysis.Languages,
                Warnings = analysis.Warnings,
            });
        }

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
            var review = await _reviewRepository.GetAsync(reviewId, UserId(), cancellationToken).ConfigureAwait(false);
            if (review is null)
            {
                return new(404, new UilmImportReviewKeysResponse { IsSuccess = false, Errors = Error(_reviewIdField, UilmImportErrorCodes.ReviewNotFound) });
            }

            var search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim();
            var (total, rows) = await _reviewRepository.GetRowsAsync(reviewId, request.Status, request.ModuleName, search, request.Page, request.PageSize, cancellationToken).ConfigureAwait(false);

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

        public async Task<UilmImportMutationOutcome<BaseMutationResponse>> ApplyAsync(UilmImportRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var fileId = ValidFileId(request.FileId);
            if (fileId is null)
            {
                return ApplyError(400, _fileIdField, UilmImportErrorCodes.FileIdRequired);
            }

            var reviewId = request.ReviewId?.Trim() ?? string.Empty;
            var outcome = await CheckAsync(request, reviewId, fileId, cancellationToken).ConfigureAwait(false);
            if (outcome is not null)
            {
                var code = outcome.Response.Errors?.Values.FirstOrDefault() ?? string.Empty;
                LogApplyRefused(_logger, reviewId, code);
                return outcome;
            }

            await _keyManagementService.SendUilmImportEvent(new UilmImportRequest
            {
                FileId = fileId,
                MessageCoRelationId = request.MessageCoRelationId,
                ReviewId = reviewId,
                ContentHash = request.ContentHash,
            }).ConfigureAwait(false);

            LogApplied(_logger, reviewId, fileId);
            return new(200, new BaseMutationResponse { IsSuccess = true });
        }

        /// <summary>SPEC20 §6.6 steps 1–8: null when the review can be queued, otherwise the refusal.</summary>
        private async Task<UilmImportMutationOutcome<BaseMutationResponse>?> CheckAsync(UilmImportRequest request, string reviewId, string fileId, CancellationToken cancellationToken)
        {
            var userId = UserId();
            var review = reviewId.Length == 0 ? null : await _reviewRepository.GetAsync(reviewId, userId, cancellationToken).ConfigureAwait(false);
            if (review is null)
            {
                return ApplyError(400, _reviewIdField, UilmImportErrorCodes.ReviewNotFound);
            }
            if (!string.Equals(review.FileId, fileId, StringComparison.Ordinal))
            {
                return ApplyError(400, _fileIdField, UilmImportErrorCodes.ReviewFileMismatch);
            }
            if (review.AppliedAt is not null)
            {
                return ApplyError(409, _reviewIdField, UilmImportErrorCodes.ReviewAlreadyApplied);
            }
            if (!string.Equals(review.ContentHash, request.ContentHash, StringComparison.Ordinal)
                || !string.Equals(review.ReviewFingerprint, request.ReviewFingerprint, StringComparison.Ordinal))
            {
                return ApplyError(400, _reviewIdField, UilmImportErrorCodes.ReviewMismatch);
            }

            // The file again: the same bytes, then the same project state.
            var read = await ReadAsync(fileId).ConfigureAwait(false);
            if (read.Code is UilmImportErrorCodes.FileNotFound or UilmImportErrorCodes.FileDownloadFailed)
            {
                return ApplyError(read.Status, _fileIdField, read.Code);
            }
            if (read.Code is not null || !string.Equals(read.Hash, review.ContentHash, StringComparison.Ordinal))
            {
                return ApplyError(409, _reviewIdField, UilmImportErrorCodes.FileChanged);
            }

            var analysis = await UilmImportProject.AnalyzeAsync(read.File!, _keyRepository, _languageService).ConfigureAwait(false);
            if (!string.Equals(analysis.Fingerprint, review.ReviewFingerprint, StringComparison.Ordinal))
            {
                return ApplyError(409, _reviewIdField, UilmImportErrorCodes.KeysChangedAfterReview);
            }

            if (review.Summary.NewKeys + review.Summary.ChangedKeys == 0)
            {
                return ApplyError(400, _reviewIdField, UilmImportErrorCodes.NothingToImport);
            }

            // Only one request applies a review; the other is told it is already applied.
            if (!await _reviewRepository.MarkAppliedAsync(reviewId, userId, DateTime.UtcNow, cancellationToken).ConfigureAwait(false))
            {
                return ApplyError(409, _reviewIdField, UilmImportErrorCodes.ReviewAlreadyApplied);
            }

            return null;
        }
    }
}
