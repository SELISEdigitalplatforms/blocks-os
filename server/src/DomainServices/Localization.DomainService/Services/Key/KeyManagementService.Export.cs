using Blocks.Genesis;
using ClosedXML.Excel;
using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Shared.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Key export (SPEC23): the request is checked and recorded as <c>InProgress</c> before it is queued; the worker
    /// writes the file, uploads it as a Private Storage file, finishes the record once as <c>Ready</c> or <c>Failed</c>
    /// with a reason, and the consumer sends one notification.
    /// </summary>
    public partial class KeyManagementService
    {
        private const string ExportStorageDirectory = "Blocks-Language-Export";
        private const string ExportReportName = "UILM Export Data";

        /// <summary>The waits before each retry of the record's final update (3 retries).</summary>
        internal static IReadOnlyList<TimeSpan> ExportRecordRetryDelays { get; set; } =
            [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(1600)];

        // ---- Queue (POST /Key/UilmExport) ----

        public async Task<UilmExportResponse> QueueUilmExportAsync(UilmExportRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            var errors = new Dictionary<string, string>();
            if (!Enum.IsDefined(request.OutputType) || !UilmExportFileNames.IsSupported(request.OutputType))
            {
                errors[nameof(UilmExportRequest.OutputType)] = UilmExportErrorCodes.UnsupportedOutputType;
            }
            if (request.StartDate.HasValue && request.EndDate.HasValue && request.StartDate.Value > request.EndDate.Value)
            {
                errors[nameof(UilmExportRequest.EndDate)] = UilmExportErrorCodes.InvalidDateRange;
            }
            if (request.MessageCoRelationId?.Length > UilmExportRequest.MaxCorrelationIdLength)
            {
                errors[nameof(UilmExportRequest.MessageCoRelationId)] = UilmExportErrorCodes.TooLong;
            }
            if (errors.Count > 0)
            {
                return Refused(errors);
            }

            var projectLanguages = await _keyRepository.GetAllLanguagesAsync(string.Empty) ?? [];
            var (languages, ignoredLanguages) = NormalizeExportLanguages(request.Languages, projectLanguages);
            if (languages.Count == 0 && ignoredLanguages.Count > 0)
            {
                return Refused(new Dictionary<string, string> { [nameof(UilmExportRequest.Languages)] = UilmExportErrorCodes.NoKnownLanguages });
            }
            if (await GetLanguageSetting() is null)
            {
                return Refused(new Dictionary<string, string> { [nameof(UilmExportRequest.Languages)] = UilmExportErrorCodes.NoDefaultLanguage });
            }

            var requestedAt = DateTime.UtcNow;
            var record = new UilmExportedFile
            {
                FileId = Guid.NewGuid().ToString(),
                FileName = UilmExportFileNames.For(request.OutputType, requestedAt),
                CreateDate = requestedAt,
                CreatedBy = BlocksContext.GetContext()?.UserId ?? SystemUserId,
                Status = UilmExportStatus.InProgress,
                OutputType = request.OutputType.ToString(),
                ModuleIds = (request.AppIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList(),
                Languages = languages,
                IgnoredLanguages = ignoredLanguages,
                StartDate = request.StartDate,
                EndDate = request.EndDate,
                MessageCoRelationId = request.MessageCoRelationId,
            };
            await _keyRepository.SaveUilmExportedFileAsync(record);

            try
            {
                await _messageClient.SendToConsumerAsync(
                    new ConsumerMessage<UilmExportEvent>
                    {
                        ConsumerName = Utilities.Constants.UilmImportExportQueue,
                        Payload = new UilmExportEvent
                        {
                            FileId = record.FileId,
                            FileName = record.FileName,
                            RequestedAt = requestedAt,
                            MessageCoRelationId = request.MessageCoRelationId,
                            ProjectKey = BlocksContext.GetContext()?.TenantId ?? "",
                            AppIds = request.AppIds!,
                            CallerTenantId = request.CallerTenantId,
                            EndDate = request.EndDate,
                            StartDate = request.StartDate,
                            Languages = languages,
                            OutputType = request.OutputType,
                            ReferenceFileId = request.ReferenceFileId
                        }
                    }
                );
            }
            catch (Exception ex)
            {
                LogExportQueueFailed(_logger, ex, record.FileId);
                await TryFinishRecordAsync(Finished(record, UilmExportStatus.Failed, UilmExportErrorCodes.QueueFailed,
                    UilmExportErrorCodes.MessageFor(UilmExportErrorCodes.QueueFailed)));
                throw;
            }

            LogExportQueued(_logger, record.FileId, record.OutputType, languages.Count, ignoredLanguages.Count);
            return new UilmExportResponse { IsSuccess = true, FileId = record.FileId, FileName = record.FileName };
        }

        private static UilmExportResponse Refused(Dictionary<string, string> errors) =>
            new() { IsSuccess = false, Errors = errors };

        /// <summary>
        /// The requested languages in the project's spelling (matched ignoring case, in request order, without repeats),
        /// and the requested entries the project does not have. Blank entries are dropped; none requested means all.
        /// </summary>
        internal static (List<string> Languages, List<string> Ignored) NormalizeExportLanguages(
            IEnumerable<string>? requested, IEnumerable<BlocksLanguage> projectLanguages)
        {
            var byCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var code in projectLanguages.Select(l => l?.LanguageCode).OfType<string>().Where(c => c.Length > 0))
            {
                byCode.TryAdd(code, code);
            }

            var languages = new List<string>();
            var ignored = new List<string>();
            foreach (var entry in requested ?? [])
            {
                var trimmed = entry?.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    continue;
                }
                if (byCode.TryGetValue(trimmed, out var code))
                {
                    if (!languages.Contains(code, StringComparer.Ordinal))
                    {
                        languages.Add(code);
                    }
                }
                else if (!ignored.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                {
                    ignored.Add(trimmed);
                }
            }
            return (languages, ignored);
        }

        // ---- Read (GET /Key/GetUilmExport; the list is GetUilmExportedFilesAsync) ----

        public async Task<UilmExportedFile?> GetUilmExportAsync(string fileId)
        {
            var record = await _keyRepository.GetUilmExportedFileAsync(fileId);
            return record?.WithEffectiveStatus(DateTime.UtcNow);
        }

        // ---- Worker ----

        public async Task<UilmExportOutcome> RunUilmExportAsync(UilmExportEvent request)
        {
            ArgumentNullException.ThrowIfNull(request);

            var now = DateTime.UtcNow;
            var record = await _keyRepository.GetUilmExportedFileAsync(request.FileId);
            var isLegacyEvent = record is null;
            if (record is not null && record.Status != UilmExportStatus.InProgress)
            {
                // A redelivery of a finished export (a row without a status is an old, finished one): nothing to do.
                LogExportAlreadyFinished(_logger, request.FileId, record.Status ?? UilmExportStatus.Ready);
                return OutcomeOf(record, request, shouldNotify: false);
            }

            if (record is not null && record.IsTimedOut(now))
            {
                var timedOut = Finished(record, UilmExportStatus.Failed, UilmExportErrorCodes.ExportTimedOut,
                    UilmExportErrorCodes.MessageFor(UilmExportErrorCodes.ExportTimedOut));
                var finishedHere = await TryFinishRecordAsync(timedOut);
                LogExportTimedOut(_logger, request.FileId);
                return OutcomeOf(timedOut, request, shouldNotify: finishedHere != false);
            }

            // An event queued by an API from before export records: the record is written once the export ends.
            record ??= RecordFromEvent(request, now);

            var stopwatch = Stopwatch.StartNew();
            LogExportStarted(_logger, request.FileId, request.OutputType.ToString());

            UilmExportedFile finished;
            Exception? unexpected = null;
            try
            {
                var (keyCount, sizeBytes) = await GenerateAndUploadAsync(request, record.FileName);
                finished = Finished(record, UilmExportStatus.Ready, null, null);
                finished.KeyCount = keyCount;
                finished.SizeBytes = sizeBytes;
                LogExportReady(_logger, request.FileId, request.OutputType.ToString(), keyCount, sizeBytes, stopwatch.ElapsedMilliseconds);
            }
            catch (UilmExportException ex)
            {
                finished = Finished(record, UilmExportStatus.Failed, ex.Code, ex.Message);
                LogExportFailed(_logger, ex, request.FileId, ex.Code, stopwatch.ElapsedMilliseconds);
            }
#pragma warning disable CA1031 // any other failure is recorded and reported as INTERNAL_ERROR, then rethrown by the worker.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                unexpected = ex;
                finished = Finished(record, UilmExportStatus.Failed, UilmExportErrorCodes.InternalError,
                    UilmExportErrorCodes.MessageFor(UilmExportErrorCodes.InternalError));
                LogExportFailed(_logger, ex, request.FileId, UilmExportErrorCodes.InternalError, stopwatch.ElapsedMilliseconds);
            }

            var saved = isLegacyEvent ? await TryInsertRecordAsync(finished) : await TryFinishRecordAsync(finished);
            if (saved == false)
            {
                // Another delivery finished this export first; its outcome stands and it has notified.
                LogExportAlreadyFinished(_logger, request.FileId, "finished elsewhere");
                return OutcomeOf(finished, request, shouldNotify: false, unexpected);
            }
            if (saved is null && finished.Status == UilmExportStatus.Ready)
            {
                // The file is uploaded but the history entry could not be written: report the job as failed.
                LogExportRecordFailed(_logger, request.FileId);
                finished = Finished(record, UilmExportStatus.Failed, UilmExportErrorCodes.RecordFailed,
                    UilmExportErrorCodes.MessageFor(UilmExportErrorCodes.RecordFailed));
            }

            return OutcomeOf(finished, request, shouldNotify: true, unexpected);
        }

        public async Task PublishUilmExportNotification(UilmExportOutcome outcome)
        {
            ArgumentNullException.ThrowIfNull(outcome);
            var result = await _notificationService.NotifyExportEvent(outcome);
            if (result)
            {
                _logger.LogInformation("Notification: sent succussfully messageCoRelationId: {MessageCoRelationId}, fileId={FileId}", outcome.MessageCoRelationId, outcome.FileId);
            }
            else
            {
                _logger.LogError("Notification: sending failed messageCoRelationId: {MessageCoRelationId}, fileId={FileId}", outcome.MessageCoRelationId, outcome.FileId);
            }
        }

        private static UilmExportOutcome OutcomeOf(UilmExportedFile record, UilmExportEvent request, bool shouldNotify, Exception? unexpected = null) => new()
        {
            FileId = record.FileId,
            FileName = record.FileName,
            MessageCoRelationId = record.MessageCoRelationId ?? request.MessageCoRelationId,
            // The requesting user; the worker's own user when the request had none.
            CreatedBy = record.CreatedBy is { Length: > 0 } createdBy && createdBy != SystemUserId ? createdBy : null,
            Status = record.Status ?? UilmExportStatus.Ready,
            ErrorCode = record.ErrorCode,
            ErrorMessage = record.ErrorMessage,
            KeyCount = record.KeyCount,
            ShouldNotify = shouldNotify,
            Unexpected = unexpected,
        };

        private static UilmExportedFile RecordFromEvent(UilmExportEvent request, DateTime now)
        {
            var requestedAt = request.RequestedAt ?? now;
            return new UilmExportedFile
            {
                FileId = request.FileId,
                FileName = string.IsNullOrWhiteSpace(request.FileName)
                    ? (UilmExportFileNames.IsSupported(request.OutputType) ? UilmExportFileNames.For(request.OutputType, requestedAt) : $"uilm_{request.OutputType}_{requestedAt:yyyyMMddHHmmss}")
                    : request.FileName,
                CreateDate = requestedAt,
                CreatedBy = BlocksContext.GetContext()?.UserId ?? SystemUserId,
                Status = UilmExportStatus.InProgress,
                OutputType = request.OutputType.ToString(),
                ModuleIds = request.AppIds ?? [],
                Languages = request.Languages ?? [],
                IgnoredLanguages = [],
                StartDate = request.StartDate,
                EndDate = request.EndDate,
                MessageCoRelationId = request.MessageCoRelationId,
            };
        }

        /// <summary>A copy of <paramref name="record"/> with its outcome set, for the conditional final update.</summary>
        private static UilmExportedFile Finished(UilmExportedFile record, string status, string? errorCode, string? errorMessage) => new()
        {
            FileId = record.FileId,
            FileName = record.FileName,
            CreateDate = record.CreateDate,
            CreatedBy = record.CreatedBy,
            Status = status,
            OutputType = record.OutputType,
            ModuleIds = record.ModuleIds,
            Languages = record.Languages,
            IgnoredLanguages = record.IgnoredLanguages,
            StartDate = record.StartDate,
            EndDate = record.EndDate,
            MessageCoRelationId = record.MessageCoRelationId,
            CompletedAt = DateTime.UtcNow,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage is null ? null : UilmExportErrorCodes.Limit(errorMessage),
        };

        /// <summary>True when the record was finished here, false when it was no longer in progress, null when every attempt failed.</summary>
        private Task<bool?> TryFinishRecordAsync(UilmExportedFile finished) =>
            WithRecordRetriesAsync(finished.FileId, () => _keyRepository.FinishUilmExportedFileAsync(finished));

        /// <summary>Inserts the finished record of an event without one; true when written, null when every attempt failed.</summary>
        private Task<bool?> TryInsertRecordAsync(UilmExportedFile finished) =>
            WithRecordRetriesAsync(finished.FileId, async () =>
            {
                await _keyRepository.SaveUilmExportedFileAsync(finished);
                return true;
            });

        private async Task<bool?> WithRecordRetriesAsync(string fileId, Func<Task<bool>> write)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await write();
                }
#pragma warning disable CA1031 // retried, then reported as RECORD_FAILED.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogExportRecordWriteFailed(_logger, ex, fileId, attempt + 1);
                    if (attempt >= ExportRecordRetryDelays.Count)
                    {
                        return null;
                    }
                }
                await Task.Delay(ExportRecordRetryDelays[attempt]);
            }
        }

        /// <summary>Writes the file and uploads it under the export's id and name; returns the key count and size.</summary>
        private async Task<(int KeyCount, long SizeBytes)> GenerateAndUploadAsync(UilmExportEvent request, string fileName)
        {
            if (!UilmExportFileNames.IsSupported(request.OutputType))
            {
                throw new UilmExportException(UilmExportErrorCodes.UnsupportedOutputType);
            }

            var languageSetting = await GetLanguageSetting();
            if (languageSetting is null || string.IsNullOrEmpty(languageSetting.LanguageCode))
            {
                // Every format needs the default language's code.
                throw new UilmExportException(UilmExportErrorCodes.NoDefaultLanguage);
            }

            var applications = await GetLanguageApplications(request.AppIds) ?? [];
            var resourceKeys = await _keyRepository.GetUilmResourceKeysForExportAsync(request.AppIds, request.StartDate, request.EndDate) ?? [];
            var languages = await GetExportLanguagesAsync(request.Languages);

            using var stream = request.OutputType switch
            {
                OutputType.Json => await GenerateJsonStreamAsync(languages, applications, resourceKeys, languageSetting.LanguageCode),
                OutputType.Csv => await GenerateCsvStreamAsync(languages, applications, resourceKeys, languageSetting.LanguageCode),
                OutputType.Xlsx => await GenerateXlsxStreamAsync(languages, applications, resourceKeys, languageSetting.LanguageCode),
                _ => await GenerateXlfStreamAsync(languages, applications, resourceKeys, languageSetting.LanguageCode, request.ReferenceFileId, request.ProjectKey),
            };

            var sizeBytes = stream.Length;
            await UploadExportAsync(stream, request.FileId, fileName);
            return (resourceKeys.Count, sizeBytes);
        }

        /// <summary>
        /// The project's languages, or the requested ones (matched ignoring case) in the order they were requested.
        /// File columns are ordered by code regardless; the XLF template files follow the request.
        /// </summary>
        private async Task<List<BlocksLanguage>> GetExportLanguagesAsync(List<string>? requestedLanguages)
        {
            var allLanguages = (await _keyRepository.GetAllLanguagesAsync(string.Empty) ?? [])
                .Where(l => !string.IsNullOrEmpty(l?.LanguageCode))
                .ToList();
            if (requestedLanguages is not { Count: > 0 })
            {
                return allLanguages;
            }
            return requestedLanguages
                .Where(code => !string.IsNullOrWhiteSpace(code))
                .Select(code => allLanguages.FirstOrDefault(l => string.Equals(l.LanguageCode, code.Trim(), StringComparison.OrdinalIgnoreCase)))
                .OfType<BlocksLanguage>()
                .DistinctBy(l => l.LanguageCode, StringComparer.Ordinal)
                .ToList();
        }

        private async Task<MemoryStream> GenerateJsonStreamAsync(List<BlocksLanguage> languages, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            var generator = _serviceProvider.GetRequiredService<JsonOutputGeneratorService>();
            return await generator.GenerateAsync<MemoryStream>(languages, applications, resourceKeys, defaultLanguage)
                ?? throw new InvalidOperationException("The JSON export could not be written.");
        }

        private async Task<MemoryStream> GenerateCsvStreamAsync(List<BlocksLanguage> languages, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            var generator = _serviceProvider.GetRequiredService<CsvOutputGeneratorService>();
            return await generator.GenerateAsync<MemoryStream>(languages, applications, resourceKeys, defaultLanguage)
                ?? throw new InvalidOperationException("The CSV export could not be written.");
        }

        private async Task<MemoryStream> GenerateXlsxStreamAsync(List<BlocksLanguage> languages, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            var generator = _serviceProvider.GetRequiredService<XlsxOutputGeneratorService>();
            using var workbook = await generator.GenerateAsync<XLWorkbook>(languages, applications, resourceKeys, defaultLanguage)
                ?? throw new InvalidOperationException("The XLSX export could not be written.");
            var stream = new MemoryStream();
            workbook.SaveAs(stream);
            stream.Position = 0;
            return stream;
        }

        private async Task<MemoryStream> GenerateXlfStreamAsync(List<BlocksLanguage> languages, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage, string? referenceFileId, string? projectKey)
        {
            if (!string.IsNullOrWhiteSpace(referenceFileId))
            {
                _logger.LogInformation("GenerateXlfFile: Using reference file as template with ID: {ReferenceFileId}", referenceFileId);

                Stream? template;
                try
                {
                    (_, template) = await GetFileStream(referenceFileId, projectKey ?? string.Empty);
                }
#pragma warning disable CA1031 // any download failure means the template could not be read.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    throw new UilmExportException(UilmExportErrorCodes.ReferenceFileNotFound, ex);
                }
                if (template is null)
                {
                    _logger.LogError("GenerateXlfFile: Failed to load reference file with ID: {ReferenceFileId}", referenceFileId);
                    throw new UilmExportException(UilmExportErrorCodes.ReferenceFileNotFound);
                }

                using (template)
                {
                    var languageCodes = languages.Select(l => l.LanguageCode).Where(c => !string.IsNullOrEmpty(c)).ToList();
                    var exportStreamFileMap = await GetLanguageStreamMapFromTemplate(languageCodes, template, resourceKeys);
                    try
                    {
                        return CreateZipStream(exportStreamFileMap);
                    }
                    finally
                    {
                        foreach (var entry in exportStreamFileMap.Values)
                        {
                            entry.Dispose();
                        }
                    }
                }
            }

            // No reference file: one generated XLF per target language.
            if (!UilmExportRows.LanguageCodes(languages).Any(code => code != defaultLanguage))
            {
                throw new UilmExportException(UilmExportErrorCodes.NoTargetLanguages);
            }
            var generator = _serviceProvider.GetRequiredService<XlfOutputGeneratorService>();
            return await generator.GenerateAsync<MemoryStream>(languages, applications, resourceKeys, defaultLanguage, null!)
                ?? throw new InvalidOperationException("The XLF export could not be written.");
        }

        private async Task UploadExportAsync(MemoryStream stream, string fileId, string fileName)
        {
            var metaData = new Dictionary<string, object>
            {
                ["FileName"] = new { Type = "String", Value = fileName },
                ["Report"] = new { Type = "String", Value = ExportReportName }
            };

            bool uploaded;
            try
            {
                // Private: Storage hands out signed, expiring download links for the whole translation set.
                uploaded = await _storageHelperService.SaveIntoStorage(stream, fileId, fileName, metaData, ExportStorageDirectory,
                    HelperService.StorageHelper.PrivateAccess);
            }
            catch (Exception ex) when (ex is not UilmExportException)
            {
                throw new UilmExportException(UilmExportErrorCodes.UploadFailed, ex);
            }
            if (!uploaded)
            {
                throw new UilmExportException(UilmExportErrorCodes.UploadFailed);
            }
            _logger.LogInformation("SaveUilmFile: Uploaded fileName={FileName}, fileId={NewFileId}", fileName, fileId);
        }

        private async Task<BlocksLanguage> GetLanguageSetting()
        {
            return await _keyRepository.GetLanguageSettingAsync(_blocksBaseCommand?.ClientTenantId!);
        }

        /// <summary>
        /// One <c>messages.{short}.xlf</c> per language from the template. Two languages with the same short code fail
        /// with <c>REFERENCE_LANGUAGE_COLLISION</c>; a template that cannot be read fails with <c>REFERENCE_FILE_INVALID</c>.
        /// </summary>
        private async Task<Dictionary<string, MemoryStream>> GetLanguageStreamMapFromTemplate(List<string> languages, Stream referenceStream, List<BlocksLanguageKey> resourceKeys)
        {
            var exportStreamFileMap = new Dictionary<string, MemoryStream>(StringComparer.OrdinalIgnoreCase);
            var languageByFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var language in languages)
            {
                // Use short language code for filename (e.g., "de" instead of "de-DE")
                var shortLanguageCode = language.Contains('-', StringComparison.Ordinal) ? language.Split('-')[0] : language;
                var xlfFileName = $"messages.{shortLanguageCode}.xlf";
                if (languageByFileName.TryGetValue(xlfFileName, out var other))
                {
                    foreach (var written in exportStreamFileMap.Values)
                    {
                        written.Dispose();
                    }
                    throw new UilmExportException(UilmExportErrorCodes.ReferenceLanguageCollision,
                        UilmExportErrorCodes.CollisionMessage(other, language, shortLanguageCode));
                }
                languageByFileName[xlfFileName] = language;

                _logger.LogInformation("GetLanguageStreamMapFromTemplate: Processing language: {Language}", language);

                // Build resource key-value map for this language from database
                var resourceKeyValueMap = new Dictionary<string, string>();

                foreach (var dbResource in resourceKeys)
                {
                    var resource = dbResource?.Resources?.FirstOrDefault(x => x != null && x.Culture == language);
                    if (resource != null && !string.IsNullOrEmpty(dbResource?.KeyName))
                    {
                        resourceKeyValueMap.TryAdd(dbResource.KeyName, resource.Value);
                    }
                }

                // Copy the reference stream for this language
                using (MemoryStream copyStream = new MemoryStream())
                {
                    referenceStream.Position = 0;
                    await referenceStream.CopyToAsync(copyStream);
                    copyStream.Position = 0;

                    // Write database values into the XLF template
                    var exportStream = WriteToXlf(copyStream, resourceKeyValueMap, language);
                    exportStreamFileMap.Add(xlfFileName, exportStream);
                }
            }

            return exportStreamFileMap;
        }

        /// <summary>Writes the values into a copy of the XLF template; a template that is not XLIFF fails with <c>REFERENCE_FILE_INVALID</c>.</summary>
        private MemoryStream WriteToXlf(Stream templateStream, Dictionary<string, string> resourceKeyValueMap, string targetLanguage)
        {
            XDocument document;
            try
            {
                document = XDocument.Load(templateStream);
            }
            catch (XmlException ex)
            {
                _logger.LogError(ex, "WriteToXlf: The XLF template could not be parsed");
                throw new UilmExportException(UilmExportErrorCodes.ReferenceFileInvalid, ex);
            }

            // Detect the namespace from the document root instead of hardcoding it
            XNamespace ns = document.Root?.GetDefaultNamespace() ?? "urn:oasis:names:tc:xliff:document:1.2";

            var fileElements = document.Root?.Descendants(ns + "file").ToList();
            if (fileElements == null || fileElements.Count == 0)
            {
                _logger.LogWarning("WriteToXlf: No file elements found in XLF template");
                throw new UilmExportException(UilmExportErrorCodes.ReferenceFileInvalid);
            }

            int matchedCount = 0;

            // Update the target language attribute
            foreach (var fileElement in fileElements)
            {
                fileElement.SetAttributeValue("target-language", targetLanguage);

                var body = fileElement.Element(ns + "body");
                if (body == null) continue;

                // Use Descendants to find trans-unit elements that may be nested inside <group> elements
                var transUnits = body.Descendants(ns + "trans-unit");
                foreach (var transUnit in transUnits)
                {
                    var keyName = transUnit.Element(ns + "source")?.Value;

                    if (string.IsNullOrEmpty(keyName)) continue;

                    // If we have a value from database, update the target element
                    if (resourceKeyValueMap.TryGetValue(keyName, out var value) && !string.IsNullOrEmpty(value))
                    {
                        var targetElement = transUnit.Element(ns + "target");
                        if (targetElement != null)
                        {
                            targetElement.Value = value;
                        }
                        else
                        {
                            // Create target element if it doesn't exist
                            var sourceElement = transUnit.Element(ns + "source");
                            sourceElement?.AddAfterSelf(new XElement(ns + "target", value));
                        }
                        matchedCount++;
                    }
                }
            }

            // Write the updated XML to a new stream
            var outputStream = new MemoryStream();
            document.Save(outputStream);
            outputStream.Position = 0;

            _logger.LogInformation("WriteToXlf: Successfully updated XLF for language: {Language} with {Count} matched keys out of {Total} available", targetLanguage, matchedCount, resourceKeyValueMap.Count);

            return outputStream;
        }

        private MemoryStream CreateZipStream(Dictionary<string, MemoryStream> fileStreamMap)
        {
            var zipStream = new MemoryStream();

            using (var archive = new System.IO.Compression.ZipArchive(zipStream, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                foreach (var kvp in fileStreamMap)
                {
                    var zipEntry = archive.CreateEntry(kvp.Key, System.IO.Compression.CompressionLevel.Optimal);

                    using (var entryStream = zipEntry.Open())
                    {
                        kvp.Value.Position = 0;
                        kvp.Value.CopyTo(entryStream);
                    }

                    _logger.LogInformation("CreateZipStream: Added {FileName} to ZIP archive", kvp.Key);
                }
            }

            zipStream.Position = 0;
            _logger.LogInformation("CreateZipStream: Created ZIP with {Count} files", fileStreamMap.Count);

            return zipStream;
        }

        // Logs carry ids, formats, counts and codes only: never translation values or URLs.

        [LoggerMessage(Level = LogLevel.Information, Message = "Export queued. FileId: {FileId}, Format: {OutputType}, Languages: {LanguageCount}, IgnoredLanguages: {IgnoredCount}")]
        private static partial void LogExportQueued(ILogger logger, string fileId, string? outputType, int languageCount, int ignoredCount);

        [LoggerMessage(Level = LogLevel.Error, Message = "Export could not be queued. FileId: {FileId}")]
        private static partial void LogExportQueueFailed(ILogger logger, Exception exception, string fileId);

        [LoggerMessage(Level = LogLevel.Information, Message = "Export started. FileId: {FileId}, Format: {OutputType}")]
        private static partial void LogExportStarted(ILogger logger, string fileId, string outputType);

        [LoggerMessage(Level = LogLevel.Information, Message = "Export ready. FileId: {FileId}, Format: {OutputType}, Keys: {KeyCount}, Bytes: {SizeBytes}, DurationMs: {DurationMs}")]
        private static partial void LogExportReady(ILogger logger, string fileId, string outputType, int keyCount, long sizeBytes, long durationMs);

        [LoggerMessage(Level = LogLevel.Error, Message = "Export failed. FileId: {FileId}, ErrorCode: {ErrorCode}, DurationMs: {DurationMs}")]
        private static partial void LogExportFailed(ILogger logger, Exception exception, string fileId, string errorCode, long durationMs);

        [LoggerMessage(Level = LogLevel.Information, Message = "Export already finished; nothing done. FileId: {FileId}, Status: {Status}")]
        private static partial void LogExportAlreadyFinished(ILogger logger, string fileId, string status);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Export timed out before it ran. FileId: {FileId}")]
        private static partial void LogExportTimedOut(ILogger logger, string fileId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Export record write failed. FileId: {FileId}, Attempt: {Attempt}")]
        private static partial void LogExportRecordWriteFailed(ILogger logger, Exception exception, string fileId, int attempt);

        [LoggerMessage(Level = LogLevel.Error, Message = "Export file uploaded but its record could not be finished; the file is left in Storage. FileId: {FileId}")]
        private static partial void LogExportRecordFailed(ILogger logger, string fileId);
    }
}
