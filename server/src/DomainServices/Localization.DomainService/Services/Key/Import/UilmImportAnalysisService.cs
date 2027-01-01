using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.Import;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.Logging;
using StorageDriver;

namespace Localization.DomainService.Services.Import
{
    /// <summary>The background analysis of a review (spec #305 §6.4), run by the worker's gated consumer.</summary>
    public interface IUilmImportAnalysisService
    {
        /// <summary>
        /// Analyses the review's file and sets the review <c>ready</c> (rows stored) or <c>failed</c>, then notifies its
        /// creator. A review that is gone or no longer analysing is left alone. Never throws: the review carries the outcome.
        /// </summary>
        Task AnalyseAsync(UilmImportAnalysisEvent analysisEvent, CancellationToken cancellationToken = default);
    }

    internal sealed partial class UilmImportAnalysisService : IUilmImportAnalysisService
    {
        private readonly IUilmImportReviewRepository _reviewRepository;
        private readonly IKeyRepository _keyRepository;
        private readonly ILanguageManagementService _languageService;
        private readonly IStorageDriverService _storage;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly INotificationService _notificationService;
        private readonly ILogger<UilmImportAnalysisService> _logger;
        private readonly TimeProvider _timeProvider;

        public UilmImportAnalysisService(
            IUilmImportReviewRepository reviewRepository,
            IKeyRepository keyRepository,
            ILanguageManagementService languageService,
            UilmImportFileAccess fileAccess,
            INotificationService notificationService,
            ILogger<UilmImportAnalysisService> logger,
            TimeProvider? timeProvider = null)
        {
            _reviewRepository = reviewRepository;
            _keyRepository = keyRepository;
            _languageService = languageService;
            ArgumentNullException.ThrowIfNull(fileAccess);
            _storage = fileAccess.Storage;
            _httpClientFactory = fileAccess.HttpClientFactory;
            _notificationService = notificationService;
            _logger = logger;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImportAnalysis: review {ReviewId} is gone or no longer analysing; nothing to do")]
        private static partial void LogSkipped(ILogger logger, string reviewId);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImportAnalysis: review {ReviewId} of FileId {FileId} ready: {TotalKeys} keys, {NewKeys} new, {ChangedKeys} changed, {BlockedKeys} blocked")]
        private static partial void LogReady(ILogger logger, string reviewId, string fileId, int totalKeys, int newKeys, int changedKeys, int blockedKeys);

        [LoggerMessage(Level = LogLevel.Warning, Message = "UilmImportAnalysis: review {ReviewId} of FileId {FileId} failed with {Code}")]
        private static partial void LogFailed(ILogger logger, string reviewId, string fileId, string code);

        [LoggerMessage(Level = LogLevel.Error, Message = "UilmImportAnalysis: review {ReviewId} of FileId {FileId} failed unexpectedly")]
        private static partial void LogUnexpected(ILogger logger, Exception exception, string reviewId, string fileId);

        [LoggerMessage(Level = LogLevel.Information, Message = "UilmImportAnalysis: review {ReviewId} was cancelled, replaced or timed out during its analysis; its rows were removed")]
        private static partial void LogAbandoned(ILogger logger, string reviewId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "UilmImportAnalysis: the notification of review {ReviewId} was not delivered")]
        private static partial void LogNotificationNotDelivered(ILogger logger, string reviewId);

        [LoggerMessage(Level = LogLevel.Error, Message = "UilmImportAnalysis: the notification of review {ReviewId} failed")]
        private static partial void LogNotificationFailed(ILogger logger, Exception exception, string reviewId);

        public async Task AnalyseAsync(UilmImportAnalysisEvent analysisEvent, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(analysisEvent);
            var review = await _reviewRepository.GetByIdAsync(analysisEvent.ReviewId, cancellationToken).ConfigureAwait(false);
            if (review is not null)
            {
                review = await UilmImportReviewTimeout.ApplyAsync(review, UtcNow, _reviewRepository, cancellationToken).ConfigureAwait(false);
            }
            if (review?.Status != UilmImportReviewStatus.Analysing)
            {
                LogSkipped(_logger, analysisEvent.ReviewId);
                return;
            }

            // The run claims the review (spec F2): the last run to claim owns it, so a redelivered or duplicate message
            // takes over, and a run that lost its claim can neither finish the review nor delete the owner's rows.
            var runId = Guid.NewGuid().ToString("N");
            string? claimedRunId = null;
            try
            {
                if (!await _reviewRepository.TryClaimAnalysisAsync(review.ItemId, runId, cancellationToken).ConfigureAwait(false))
                {
                    LogSkipped(_logger, analysisEvent.ReviewId);
                    return;
                }
                claimedRunId = runId;
                await _reviewRepository.DeleteOtherRunsRowsAsync(review.ItemId, runId, cancellationToken).ConfigureAwait(false);

                await RunAsync(review, runId, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // any failure ends the review failed (IMPORT_FAILED); the dispatcher would only drop the message (A7).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogUnexpected(_logger, ex, review.ItemId, review.FileId);
                await FailAsync(review, claimedRunId, UilmImportErrorCodes.ImportFailed, null, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private async Task RunAsync(UilmImportReviewDocument review, string runId, CancellationToken cancellationToken)
        {
            var metadata = await UilmImportFileReader.GetMetadataAsync(_storage, review.FileId, _logger).ConfigureAwait(false);
            if (metadata is null)
            {
                await FailAsync(review, runId, UilmImportErrorCodes.FileNotFound, null, cancellationToken).ConfigureAwait(false);
                return;
            }

            var xlf = await UilmImportProject.XlfOptionsAsync(review.XlfSettings, _languageService).ConfigureAwait(false);
            // The project's languages, read once: the parser keeps only their cultures (F1), the analysis compares with them.
            var languages = await UilmImportProject.LanguagesAsync(_languageService).ConfigureAwait(false);
            var read = await UilmImportFileReader.ReadAsync(
                _httpClientFactory, metadata, _logger, cancellationToken: cancellationToken, xlf: xlf,
                projectCultures: UilmImportProject.Cultures(languages)).ConfigureAwait(false);
            if (read.ErrorCode is not null)
            {
                await FailAsync(review, runId, read.ErrorCode, read.Problems, cancellationToken).ConfigureAwait(false);
                return;
            }

            var analysis = await UilmImportProject.AnalyzeAsync(read.Parsed!, _keyRepository, languages).ConfigureAwait(false);

            // Rows outlive the review: until its ready lifetime ends, and then until an applied import has read them (A4, A5).
            var rowsExpireAt = review.CreatedAt.Add(UilmImportLimits.AnalysisTimeout).Add(UilmImportLimits.ReviewLifetime).Add(UilmImportLimits.AppliedRowsGrace);
            foreach (var batch in analysis.Rows.Chunk(UilmImportLimits.ReviewRowInsertBatch))
            {
                if (!await StillAnalysingAsync(review, runId, cancellationToken).ConfigureAwait(false))
                {
                    await AbandonAsync(review, runId).ConfigureAwait(false);
                    return;
                }
                await _reviewRepository.InsertRowsAsync(batch.Select(r => ToDocument(review.ItemId, runId, r, rowsExpireAt)).ToList(), cancellationToken).ConfigureAwait(false);
            }

            var readyAt = UtcNow;
            var ready = new UilmImportReviewReadyUpdate
            {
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
                ExistingModuleIds = analysis.ReferencedModuleIds,
                NewModules = analysis.NewModules.Select(m => new UilmImportReviewNewModuleDocument { ItemId = m.ItemId, ModuleName = m.ModuleName }).ToList(),
                ReadyAt = readyAt,
            };
            if (!await _reviewRepository.TryMarkReadyAsync(review.ItemId, ready, readyAt.Add(UilmImportLimits.ReviewLifetime), runId, cancellationToken).ConfigureAwait(false))
            {
                await AbandonAsync(review, runId).ConfigureAwait(false);
                return;
            }

            // Rows a run that lost its claim inserted after this run cleared them.
            await _reviewRepository.DeleteOtherRunsRowsAsync(review.ItemId, runId, CancellationToken.None).ConfigureAwait(false);

            LogReady(_logger, review.ItemId, review.FileId, analysis.Summary.TotalKeys, analysis.Summary.NewKeys, analysis.Summary.ChangedKeys, analysis.Summary.BlockedKeys);
            await NotifyAsync(review, isReady: true, errorCode: null).ConfigureAwait(false);
        }

        /// <summary>The review still exists, is still analysing, this run still owns it and its timeout has not passed.</summary>
        private async Task<bool> StillAnalysingAsync(UilmImportReviewDocument review, string runId, CancellationToken cancellationToken) =>
            !UilmImportReviewTimeout.HasTimedOut(review, UtcNow)
            && await _reviewRepository.IsAnalysingAsync(review.ItemId, runId, cancellationToken).ConfigureAwait(false);

        /// <summary>
        /// The review was cancelled, replaced, claimed by another run or timed out while this analysis ran: only this
        /// run's rows go, a timed-out review is stored as failed, and nobody is notified (C3, C5; spec F2 C4, C5).
        /// </summary>
        private async Task AbandonAsync(UilmImportReviewDocument review, string? runId)
        {
            await UilmImportReviewTimeout.ApplyAsync(review, UtcNow, _reviewRepository, CancellationToken.None).ConfigureAwait(false);
            await DeleteOwnRowsAsync(review, runId).ConfigureAwait(false);
            LogAbandoned(_logger, review.ItemId);
        }

        /// <summary>The rows of this run; every row of the review when the run never claimed it (the claim itself failed).</summary>
        private Task DeleteOwnRowsAsync(UilmImportReviewDocument review, string? runId) =>
            runId is null
                ? _reviewRepository.DeleteRowsAsync(review.ItemId, CancellationToken.None)
                : _reviewRepository.DeleteRunRowsAsync(review.ItemId, runId, CancellationToken.None);

        /// <summary>
        /// <c>analysing -> failed</c> with the code and problems, while this run owns the review; the rows this run wrote are
        /// deleted, and only a review this run failed is notified.
        /// </summary>
        private async Task FailAsync(UilmImportReviewDocument review, string? runId, string code, IReadOnlyList<UilmImportProblem>? problems, CancellationToken cancellationToken)
        {
            var now = UtcNow;
            if (UilmImportReviewTimeout.HasTimedOut(review, now))
            {
                // Past its timeout the review failed with ANALYSIS_TIMED_OUT, whatever this run found.
                await AbandonAsync(review, runId).ConfigureAwait(false);
                return;
            }

            var failed = await _reviewRepository.TryMarkFailedAsync(review.ItemId, code, problems, now, now.Add(UilmImportLimits.ReviewLifetime), runId, cancellationToken).ConfigureAwait(false);
            await DeleteOwnRowsAsync(review, runId).ConfigureAwait(false);
            if (!failed)
            {
                LogAbandoned(_logger, review.ItemId);
                return;
            }

            LogFailed(_logger, review.ItemId, review.FileId, code);
            await NotifyAsync(review, isReady: false, errorCode: code).ConfigureAwait(false);
        }

        private async Task NotifyAsync(UilmImportReviewDocument review, bool isReady, string? errorCode)
        {
            try
            {
                if (!await _notificationService.NotifyImportReviewEvent(review.ItemId, review.FileId, review.CreatedBy, isReady, errorCode).ConfigureAwait(false))
                {
                    LogNotificationNotDelivered(_logger, review.ItemId);
                }
            }
#pragma warning disable CA1031 // a failed notification is logged; the console's status poll still sees the review.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogNotificationFailed(_logger, ex, review.ItemId);
            }
        }

        private static UilmImportReviewKeyDocument ToDocument(string reviewId, string runId, UilmImportAnalyzedRow row, DateTime expiresAt) => new()
        {
            ReviewId = reviewId,
            RunId = runId,
            RowIndex = row.Row.RowIndex,
            ModuleName = row.Row.ModuleName,
            ModuleId = row.ModuleId,
            KeyName = row.Row.KeyName,
            ExistingItemId = row.ExistingItemId,
            ExistingLastUpdateDate = row.ExistingLastUpdateDate,
            Status = row.Row.Status,
            ReasonCode = row.Row.ReasonCode,
            Changes = row.Row.Changes.Select(c => new UilmImportKeyChangeDocument { Culture = c.Culture, Current = c.Current, Incoming = c.Incoming }).ToList(),
            Incoming = row.Incoming?.Select(v => new UilmImportIncomingDocument { Culture = v.Culture, Value = v.Value, CharacterLength = v.CharacterLength }).ToList(),
            IsPartiallyTranslated = row.IsPartiallyTranslated,
            Routes = row.Routes,
            NewModuleName = row.NewModuleName,
            ExpiresAt = expiresAt,
        };
    }
}
