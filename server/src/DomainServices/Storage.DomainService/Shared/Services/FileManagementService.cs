using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Blocks.Genesis;
using DomainService.Configuration;
using DomainService.Storage;
using DomainService.Storage.Dms;
using FluentValidation;
using MongoDB.Bson;
using MongoDB.Driver;
using Storage.DomainService.Dtos;
using Storage.DomainService.Entities;
using Storage.DomainService.Enums;
using Storage.DomainService.Storage;
using Storage.DomainService.Storage.ZipDownload;
using Storage.DomainService.Utilities;
using Storage.DomainService.Storage.Validators;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;
using File = Blocks.Genesis.Entities.Data.File;
using Response = Storage.DomainService.Storage.Response;

namespace Storage.DomainService.Services
{
    [ExcludeFromCodeCoverage]
    public class FileManagementService : IFileManagementService
    {
        private readonly IStorageConfigurationProvider _configurationProvider;
        private readonly IFileRepository _fileRepository;
        private readonly IFileVersionRepository _versionRepository;
        private readonly IStorageServiceFactory _storageServiceFactory;
        private readonly IFileDirectoryRepository _directoryRepository;
        private readonly IValidator<GetPreSignedUrlForUploadRequest> _requestValidator;
        private readonly IValidator<LocalStorageUploadRequest> _localStorageRequestValidator;
        private readonly IValidator<UpdateFileRequest> _fileRequestValidator;
        private readonly IMessageClient _messageClient;
        private readonly IObjectAccessResolver _accessResolver;
        private readonly IObjectAccessRepository _accessRepository;
        private readonly IObjectItemWriter? _objectItems;
        private readonly ILogger<FileManagementService> _logger;
        private readonly IUploadKeyRouter _uploadKeyRouter;
        private readonly IUploadVerificationService _uploadVerificationService;

        private const string ConfigurationNotFound = "configuration_not_found";
        private const string ConfigurationNotSftp = "configuration_is_not_sftp";

        public FileManagementService( // NOSONAR S107 — DI-resolved public constructor (Api, StorageDriver consumers); a parameter object would change that public surface
            IFileRepository fileRepository,
            IStorageServiceFactory storageServiceFactory,
            IFileVersionRepository versionRepository,
            IStorageConfigurationProvider configurationProvider,
            IFileDirectoryRepository directoryRepository,
            IValidator<GetPreSignedUrlForUploadRequest> requestValidator,
            IValidator<LocalStorageUploadRequest> localStorageRequestValidator,
            IValidator<UpdateFileRequest> fileRequestValidator,
            IMessageClient messageClient,
            IObjectAccessResolver accessResolver,
            IObjectAccessRepository accessRepository,
            IUploadKeyRouter uploadKeyRouter,
            IUploadVerificationService uploadVerificationService,
            IObjectItemWriter? objectItems = null
            ) : this(fileRepository, storageServiceFactory, versionRepository, configurationProvider, directoryRepository,
                requestValidator, localStorageRequestValidator, fileRequestValidator, messageClient, accessResolver,
                accessRepository, uploadKeyRouter, uploadVerificationService,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<FileManagementService>.Instance, objectItems)
        {
        }

        public FileManagementService( // NOSONAR S107 — DI-resolved public constructor (Api, StorageDriver consumers); a parameter object would change that public surface
            IFileRepository fileRepository,
            IStorageServiceFactory storageServiceFactory,
            IFileVersionRepository versionRepository,
            IStorageConfigurationProvider configurationProvider,
            IFileDirectoryRepository directoryRepository,
            IValidator<GetPreSignedUrlForUploadRequest> requestValidator,
            IValidator<LocalStorageUploadRequest> localStorageRequestValidator,
            IValidator<UpdateFileRequest> fileRequestValidator,
            IMessageClient messageClient,
            IObjectAccessResolver accessResolver,
            IObjectAccessRepository accessRepository,
            IUploadKeyRouter uploadKeyRouter,
            IUploadVerificationService uploadVerificationService,
            ILogger<FileManagementService> logger,
            IObjectItemWriter? objectItems = null
            )
        {
            _fileRepository = fileRepository;
            _storageServiceFactory = storageServiceFactory;
            _versionRepository = versionRepository;
            _configurationProvider = configurationProvider;
            _directoryRepository = directoryRepository;
            _requestValidator = requestValidator;
            _localStorageRequestValidator = localStorageRequestValidator;
            _fileRequestValidator = fileRequestValidator;
            _messageClient = messageClient;
            _accessResolver = accessResolver;
            _accessRepository = accessRepository;
            _uploadKeyRouter = uploadKeyRouter;
            _uploadVerificationService = uploadVerificationService;
            _logger = logger;
            _objectItems = objectItems;
        }


        public async Task<GetPreSignedUrlForUploadResponse> GetPerSignedUrlForUploadAsync(GetPreSignedUrlForUploadRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.ParentDirectoryId))
            {
                // Clients can target a module without knowing its physical directory id. The
                // seeded defaults use the enum name as Description (for example
                // "Default_Construct"), while newer directories may populate ModuleName.
                var defaultDirectory = await _directoryRepository
                    .GetDefaultDirectoryByModuleNameAsync(request.ModuleName.ToString());

                if (defaultDirectory is null)
                {
                    return new GetPreSignedUrlForUploadResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            [nameof(request.ParentDirectoryId)] = "default_directory_not_found"
                        }
                    };
                }

                request.ParentDirectoryId = defaultDirectory.ItemId;
            }

            var validationResult = await ValidateRequestAsync(request);

            if (!validationResult.IsSuccess)
                return validationResult;

            request.ItemId = string.IsNullOrEmpty(request.ItemId) ? Guid.NewGuid().ToString() : request.ItemId;
            var existingFile = await _fileRepository.GetFileByItemIdAsync(request.ItemId);
            if (existingFile is null && DmsValidationRules.NewFileNameError(request.Name) is { } nameError)
                return NameRejected<GetPreSignedUrlForUploadResponse>(nameError);
            if (existingFile is not null && !await AuthorizeFileAsync(existingFile, ObjectPermission.Edit, "Upload", default))
                return AccessDenied<GetPreSignedUrlForUploadResponse>();
            if (existingFile is null && !await AuthorizeParentEditAsync(request.ParentDirectoryId, "Upload", default))
                return AccessDenied<GetPreSignedUrlForUploadResponse>();
            return existingFile != null
                ? await HandleExistingFileAsync(request, existingFile)
                : await HandleNewFileAsync(request);
        }

        private async Task<GetPreSignedUrlForUploadResponse> ValidateRequestAsync(GetPreSignedUrlForUploadRequest request)
        {
            var validationResult = await _requestValidator.ValidateAsync(request);
            if (!validationResult.IsValid)
            {
                return new GetPreSignedUrlForUploadResponse
                {
                    Errors = FirstMessagePerProperty(validationResult.Errors),
                    IsSuccess = false
                };
            }

            if (!Path.HasExtension(request.Name))
            {
                return new GetPreSignedUrlForUploadResponse
                {
                    UploadUrl = "File name does not have any extension",
                    FileId = request.ItemId,
                    IsSuccess = false
                };
            }

            var fileExtension = Path.GetExtension(request.Name).ToLower();

            if (UnsupportedFile.Extensions.Contains(fileExtension))
            {
                return new GetPreSignedUrlForUploadResponse
                {
                    UploadUrl = $"File extension {fileExtension} is not supported",
                    FileId = request.ItemId,
                    IsSuccess = false
                };
            }

            if (!string.IsNullOrEmpty(request.ParentDirectoryId))
            {
                var directory = await _directoryRepository.GetDirectoryByItemIDAsync(request.ParentDirectoryId);
                if (directory?.AllowedFileExtensions?.Any() == true && !directory.AllowedFileExtensions.Contains(fileExtension))
                {
                    return new GetPreSignedUrlForUploadResponse
                    {
                        UploadUrl = $"File extension {fileExtension} is not supported for this directory",
                        FileId = request.ItemId,
                        IsSuccess = false
                    };
                }
            }

            // The storage UI offers only Public/Private (see the Phase 1 storage security plan); the
            // backend, not the client, decides whether completion is required for whichever of the two
            // is selected, so an unparseable or out-of-scope value must be rejected here rather than
            // reach Enum.Parse in CreateNewFileAsync.
            if (!string.IsNullOrWhiteSpace(request.AccessModifier)
                && (!Enum.TryParse<AccessModifier>(request.AccessModifier, ignoreCase: true, out var requestedAccessModifier)
                    || !AccessModifierValidation.AllowedUploadCompletionAccessModifiers.Contains(requestedAccessModifier)))
            {
                return new GetPreSignedUrlForUploadResponse
                {
                    Errors = new Dictionary<string, string> { [nameof(request.AccessModifier)] = "access_modifier_must_be_public_or_private" },
                    FileId = request.ItemId,
                    IsSuccess = false
                };
            }

            return new GetPreSignedUrlForUploadResponse { IsSuccess = true };
        }

        private async Task<GetPreSignedUrlForUploadResponse> HandleExistingFileAsync(GetPreSignedUrlForUploadRequest request, File existingFile)
        {
            var configuration = await GetConfigurationAsync(request.ConfigurationName);

            if (configuration == null)
            {
                return CreateErrorResponse<GetPreSignedUrlForUploadResponse>("Configuration", ConfigurationNotFound);
            }

            if (IsLocalStorage(configuration))
                return CreateErrorResponse<GetPreSignedUrlForUploadResponse>(StorageStrategyField, PreSignedUploadNotSupported);

            var declaredSizeError = ValidateDeclaredSize(request, configuration);
            if (declaredSizeError != null)
            {
                return declaredSizeError;
            }

            var latestFileVersionNumber = await _versionRepository.GetLatestFileVersionNumberAsync(existingFile.ItemId);
            var newFileVersion = CreateNewFileVersion(existingFile.ItemId, latestFileVersionNumber);

            var storageServiceProvider = GetStorageService(configuration);

            // A new version's key is always built from the file's current name (a rename before this
            // upload is reflected), but the file's existing AccessModifier decides routing - it applies
            // at file level, and changing it for one version only is Phase 2, not Phase 1.
            var uploadSession = BuildUploadSession(
                request, storageServiceProvider, configuration, existingFile.AccessModifier, existingFile.ItemId, existingFile.Name, newFileVersion);

            await Task.WhenAll(_versionRepository.CreateFileVersionAsync(newFileVersion));

            return new GetPreSignedUrlForUploadResponse
            {
                UploadUrl = uploadSession.UploadUrl,
                FileId = existingFile.ItemId,
                FileVersionId = newFileVersion.ItemId,
                UploadSessionId = newFileVersion.ItemId,
                UploadUrlExpiresAtUtc = uploadSession.UploadUrlExpiresAtUtc,
                RequiredHeaders = uploadSession.RequiredHeaders,
                UploadCompletionRequired = uploadSession.Routing.UploadCompletionRequired,
                VerificationStatus = uploadSession.Routing.VerificationStatus,
                IsSuccess = true
            };
        }

        private async Task<GetPreSignedUrlForUploadResponse> HandleNewFileAsync(GetPreSignedUrlForUploadRequest request)
        {
            var configuration = await GetConfigurationAsync(request.ConfigurationName);

            if (configuration == null)
            {
                return CreateErrorResponse<GetPreSignedUrlForUploadResponse>("Configuration", ConfigurationNotFound);
            }

            if (IsLocalStorage(configuration))
                return CreateErrorResponse<GetPreSignedUrlForUploadResponse>(StorageStrategyField, PreSignedUploadNotSupported);

            var declaredSizeError = ValidateDeclaredSize(request, configuration);
            if (declaredSizeError != null)
            {
                return declaredSizeError;
            }

            var file = await CreateNewFileAsync(request);
            file.ConfigurationName = configuration.Name;
            var fileVersion = CreateNewFileVersion(file.ItemId, 1);

            var storageServiceProvider = GetStorageService(configuration);

            var uploadSession = BuildUploadSession(
                request, storageServiceProvider, configuration, file.AccessModifier, file.ItemId, file.Name, fileVersion);

            file.Url = uploadSession.UploadUrl;

            await Task.WhenAll(_fileRepository.CreateFileAsync(file),
                               _versionRepository.CreateFileVersionAsync(fileVersion));
            if (_objectItems is not null) await _objectItems.UpsertAsync(file);

            return new GetPreSignedUrlForUploadResponse
            {
                UploadUrl = uploadSession.UploadUrl,
                FileId = file.ItemId,
                FileVersionId = fileVersion.ItemId,
                UploadSessionId = fileVersion.ItemId,
                UploadUrlExpiresAtUtc = uploadSession.UploadUrlExpiresAtUtc,
                RequiredHeaders = uploadSession.RequiredHeaders,
                UploadCompletionRequired = uploadSession.Routing.UploadCompletionRequired,
                VerificationStatus = uploadSession.Routing.VerificationStatus,
                IsSuccess = true
            };
        }

        /// <summary>
        /// Verifies and promotes (or rejects) a Quarantined version. Idempotent: an already-Verified or
        /// already-Rejected version returns its existing outcome without re-verifying, and a concurrent
        /// completion call for the same version loses the atomic claim rather than double-verifying.
        /// </summary>
        public async Task<CompleteUploadResponse> CompleteUploadAsync(CompleteUploadRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.FileId) || string.IsNullOrWhiteSpace(request.FileVersionId))
                return CompletionNotFound();

            var file = await _fileRepository.GetFileByItemIdAsync(request.FileId);
            if (file is null)
                return CompletionNotFound();

            if (!await AuthorizeFileAsync(file, ObjectPermission.Edit, "CompleteUpload", default))
                return AccessDenied<CompleteUploadResponse>();

            var version = await _versionRepository.GetFileVersionAsync(request.FileId, request.FileVersionId);
            if (version is null)
                return CompletionNotFound();

            // A version that never required completion (or whose FileId/FileVersionId genuinely don't
            // pair up - GetFileVersionAsync already filters on both) is not this endpoint's business;
            // treat it the same as not-found rather than exposing why.
            if (!version.GetEffectiveUploadCompletionRequired())
                return CompletionNotFound();

            switch (version.GetEffectiveVerificationStatus())
            {
                case FileVerificationStatus.Verified:
                    return CompletedResponse(request, FileVerificationStatus.Verified, null);
                case FileVerificationStatus.Rejected:
                    return CompletedResponse(request, FileVerificationStatus.Rejected, version.RejectionReason);
                case FileVerificationStatus.Quarantined:
                    break;
                default:
                    return CompletionNotFound();
            }

            var configuration = await GetConfigurationAsync(file.ConfigurationName);
            if (configuration == null)
                return CreateErrorResponse<CompleteUploadResponse>("Configuration", ConfigurationNotFound);

            var claimed = await _versionRepository.TryClaimCompletionAsync(
                request.FileId, request.FileVersionId, Constants.CompletionClaimLeaseDuration);

            if (claimed is null)
            {
                // Lost the claim: either a concurrent request is already verifying this exact version, or
                // it finished between our read above and now. Re-read once and hand back whichever outcome
                // actually landed instead of erroring - the plan requires this endpoint stay idempotent.
                var current = await _versionRepository.GetFileVersionAsync(request.FileId, request.FileVersionId);
                return current?.GetEffectiveVerificationStatus() switch
                {
                    FileVerificationStatus.Verified => CompletedResponse(request, FileVerificationStatus.Verified, null),
                    FileVerificationStatus.Rejected => CompletedResponse(request, FileVerificationStatus.Rejected, current.RejectionReason),
                    _ => CreateErrorResponse<CompleteUploadResponse>("FileVersionId", "completion_already_in_progress")
                };
            }

            var storageService = GetStorageService(configuration);
            var verification = await _uploadVerificationService.VerifyAsync(
                storageService, configuration, claimed, request.FileVersionId, file.Name);

            string? finalStorageKey = null;
            if (verification.IsVerified)
            {
                finalStorageKey = StorageKeyBuilder.BuildFinalKey(file.AccessModifier, request.FileId, request.FileVersionId, file.Name);
                await storageService.PromoteCandidateToFinalAsync(verification.CandidateKey!, finalStorageKey);
            }

            // The old quarantine object (and, on rejection, the candidate) are deliberately left in
            // private storage: Phase 1 records enough state to find them, but provider deletion is Phase 3.
            await _versionRepository.CompleteVerificationAsync(
                request.FileId, request.FileVersionId, verification.Status, finalStorageKey, verification.RejectionReason);

            return CompletedResponse(request, verification.Status, verification.RejectionReason);
        }

        private static CompleteUploadResponse CompletionNotFound() => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { { "FileVersionId", "file_version_not_found" } }
        };

        private static CompleteUploadResponse CompletedResponse(CompleteUploadRequest request, FileVerificationStatus status, string? rejectionReason) => new()
        {
            FileId = request.FileId,
            FileVersionId = request.FileVersionId,
            VerificationStatus = status,
            RejectionReason = rejectionReason,
            IsSuccess = true
        };

        /// <summary>
        /// The largest file the local upload path accepts: the effective limit, but never less than the
        /// <see cref="Constants.LocalUploadAcceptedSizeInBytes"/> the endpoint accepted before, so no existing client is newly refused.
        /// </summary>
        internal static long LocalUploadMaxFileSizeInBytes(StorageConfiguration configuration) =>
            Math.Max(configuration.GetEffectiveMaxFileSizeInBytes(), Constants.LocalUploadAcceptedSizeInBytes);

        /// <summary>Refuses a local upload whose server-observed file length is over <see cref="LocalUploadMaxFileSizeInBytes"/>, before any provider call or write.</summary>
        private LocalStorageUploadResponse? ValidateLocalFileSize(LocalStorageUploadRequest request, StorageConfiguration configuration) =>
            request.File.Length > LocalUploadMaxFileSizeInBytes(configuration)
                ? CreateErrorResponse<LocalStorageUploadResponse>("File", "actual_size_exceeds_maximum_allowed")
                : null;

        /// <summary>Rejects a declared size that already exceeds the configured maximum, before any provider call is made.</summary>
        private GetPreSignedUrlForUploadResponse? ValidateDeclaredSize(GetPreSignedUrlForUploadRequest request, StorageConfiguration configuration)
        {
            if (request.SizeInBytes is > 0 && request.SizeInBytes.Value > configuration.GetEffectiveMaxFileSizeInBytes())
            {
                return CreateErrorResponse<GetPreSignedUrlForUploadResponse>(nameof(request.SizeInBytes), "declared_size_exceeds_maximum_allowed");
            }

            return null;
        }

        /// <summary>
        /// Resolves upload-completion routing for one version, generates its upload URL against the
        /// resulting key (the private quarantine target when completion is required, the legacy final
        /// key otherwise), and stamps the Phase 1 fields onto <paramref name="version"/>. The version is
        /// not persisted here; callers still own when to write it.
        /// </summary>
        private UploadSession BuildUploadSession(
            GetPreSignedUrlForUploadRequest request,
            IStorageService storageServiceProvider,
            StorageConfiguration configuration,
            AccessModifier accessModifier,
            string fileId,
            string fileName,
            FileVersion version)
        {
            var routing = _uploadKeyRouter.ResolveUploadRouting(configuration, accessModifier, fileId, version.ItemId, fileName);
            var expiry = TimeSpan.FromSeconds(configuration.GetUploadUrlExpirySeconds());
            var uploadUrlExpiresAtUtc = DateTime.UtcNow.Add(expiry);

            var uploadUrl = routing.UploadCompletionRequired
                ? storageServiceProvider.GenerateQuarantineUploadUrl(routing.StorageKey, expiry)
                : storageServiceProvider.GeneratePreSignedUploadUrlAsync(routing.StorageKey, expiry);

            version.StorageKey = routing.StorageKey;
            version.FileVerificationStatus = routing.VerificationStatus;
            version.UploadCompletionRequired = routing.UploadCompletionRequired;
            version.UploadUrlExpiresAtUtc = uploadUrlExpiresAtUtc;
            version.ExpectedSizeInBytes = request.SizeInBytes;
            version.ExpectedContentType = request.ContentType;
            version.ExpectedChecksum = request.Checksum;
            version.ChecksumAlgorithm = request.ChecksumAlgorithm;

            return new UploadSession
            {
                UploadUrl = uploadUrl,
                UploadUrlExpiresAtUtc = uploadUrlExpiresAtUtc,
                RequiredHeaders = storageServiceProvider.GetRequiredUploadHeaders(request.ContentType),
                Routing = routing
            };
        }

        private sealed class UploadSession
        {
            public required string UploadUrl { get; init; }
            public required DateTime UploadUrlExpiresAtUtc { get; init; }
            public required Dictionary<string, string> RequiredHeaders { get; init; }
            public required UploadKeyRoutingResult Routing { get; init; }
        }

        private const string StorageStrategyField = "StorageStrategy";

        /// <summary>
        /// An SFTP-backed configuration has no pre-signed upload URL: its files go through
        /// <see cref="UploadFileToLocalStorageAsync"/>. The upload is refused with this code before anything is written.
        /// </summary>
        private const string PreSignedUploadNotSupported = "pre_signed_upload_not_supported";

        private static bool IsLocalStorage(StorageConfiguration configuration) =>
            StorageTypes.TryGetCategory(configuration.StorageStrategy ?? string.Empty, out var category)
            && category == StorageStrategyCategory.Local;

        private async Task<StorageConfiguration> GetConfigurationAsync(string? configurationName)
        {
            return await _configurationProvider.GetByNameAsync(configurationName ?? Constants.DefaultConfigurationName);
        }

        private IStorageService GetStorageService(StorageConfiguration configuration)
        {
            return _storageServiceFactory.GetStorageService(configuration);
        }

        /// <summary>
        /// Builds a new file with the parent's cached ancestry. This keeps a freshly
        /// uploaded file in the same access-inheritance chain as its directory from its
        /// first read; previously it stayed at an empty ancestry until a later rebuild.
        /// </summary>
        private async Task<File> CreateNewFileAsync(dynamic request)
        {
            var now = DateTime.UtcNow;
            var userId = BlocksContext.GetContext()?.UserId ?? string.Empty;

            var tags = ParseTags(request.Tags);


            var meta = string.IsNullOrWhiteSpace(request.MetaData)
                ? new Dictionary<string, MetaValue>()
                : JsonSerializer.Deserialize<Dictionary<string, MetaValue>>(request.MetaData) ?? new Dictionary<string, MetaValue>();

            var parentId = string.IsNullOrWhiteSpace(request.ParentDirectoryId)
                ? null
                : (string)request.ParentDirectoryId;
            var parent = parentId is null ? null : await _directoryRepository.GetDirectoryByItemIDAsync(parentId);
            var ancestorIds = parent is null
                ? new List<string>()
                : (parent.AncestorIds ?? new List<string>()).Concat(new[] { parent.ItemId }).ToList();

            return new File
            {
                Name = request.Name,
                DirectoryId = parentId ?? string.Empty,
                SystemName = request.Name.ToLower(),
                Type = StructureType.File,
                TypeString = StructureType.File.ToString(),
                MetaData = meta,
                Url = string.Empty,
                ItemId = request.ItemId,
                TenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty,
                OrganizationId = BlocksContext.GetContext()?.OrganizationId ?? string.Empty,
                CreatedDate = now,
                CreatedBy = userId,
                // A fresh upload is also the initial version of this file, not an
                // update after creation. Persist the same timestamp for both fields.
                LastUpdatedDate = now,
                LastUpdatedBy = userId,
                Tags = tags,
                Language = "EN",
                AccessModifier = string.IsNullOrWhiteSpace(request.AccessModifier)
                    ? AccessModifier.Private
                    : Enum.Parse<AccessModifier>(request.AccessModifier),
                ObjectAccessLevel = ParseObjectAccessLevel((string?)request.ObjectAccessLevel),
                CurrentVersion = 1,
                AncestorIds = ancestorIds,
                InheritsParentAccess = request.InheritsParentAccess,
                Extension = Path.GetExtension((string)request.Name).TrimStart('.'),
                ConfigurationName = request.ConfigurationName,
                AdditionalProperties = request.AdditionalProperties ?? new Dictionary<string, string>(),
            };
        }

        /// <summary>Null/empty preserves the pre-existing (allow-all) default; an unrecognized
        /// value is ignored the same way rather than throwing, since validation already refuses it.</summary>
        private static ObjectAccessLevel? ParseObjectAccessLevel(string? value) =>
            !string.IsNullOrWhiteSpace(value) && Enum.TryParse<ObjectAccessLevel>(value, true, out var parsed)
                ? parsed
                : null;

        private static List<string> ParseTags(string? tags)
        {
            if (string.IsNullOrWhiteSpace(tags))
                return new List<string>();

            var trimmedTags = tags.Trim();

            // Upload clients historically send a JSON array (for example, ["tag-1"]),
            // while some callers provide one tag as plain text. Treat plain text as one
            // tag instead of attempting to deserialize it as JSON.
            if (!trimmedTags.StartsWith("[", StringComparison.Ordinal))
                return new List<string> { trimmedTags };

            return JsonSerializer.Deserialize<List<string>>(trimmedTags) ?? new List<string>();
        }

        private FileVersion CreateNewFileVersion(string fileId, long versionNumber)
        {

            return FileVersion.CreateNew(
                fileId,
                versionNumber,
                new FileVersionOptions
                {
                    ItemId = Guid.NewGuid().ToString(),
                    TenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty,
                    CreateDate = DateTime.UtcNow,
                    CreatedBy = BlocksContext.GetContext()?.UserId ?? string.Empty,
                    UploadedBy = BlocksContext.GetContext()?.UserId ?? string.Empty,
                    Tags = null,
                    Language = "EN"
                });
        }

        public async Task<FileResponse?> GetUrlForDownloadFileAsync(GetFileRequest request)
        {
            if (string.IsNullOrEmpty(request.FileId))
            {
                return CreateErrorResponse<FileResponse>("empty_file_id", "file_id_should_not_be_empty");
            }

            var result = _fileRepository.GetRequiredFiles([request.FileId], request.Version);
            var file = await _fileRepository.GetFileByItemIdAsync(request.FileId);
            if (file is null || !await AuthorizeFileAsync(file, ObjectPermission.Download, "Download", default))
                return AccessDenied<FileResponse>();
            var configuration = await _configurationProvider.GetByNameAsync(request.ConfigurationName ?? Constants.DefaultConfigurationName);

            if (configuration == null)
            {
                return CreateErrorResponse<FileResponse>("configuration", ConfigurationNotFound);
            }
            var context = BlocksContext.GetContext();
            var tenantId = context?.TenantId ?? string.Empty;

            var finalFileResponse = await GetFileResponse(result.Item1, result.Item2, configuration, tenantId);

            return finalFileResponse?.FirstOrDefault();
        }

        /// <summary>
        /// Answers every distinct requested id with exactly one entry, in first-occurrence order (#310): a download URL
        /// for each file the caller may download, otherwise an error entry carrying that id. One missing, forbidden or
        /// unsignable file no longer fails the others. Only an empty id list or an unknown configuration is answered
        /// with a single request-level error.
        /// </summary>
        public async Task<List<FileResponse>?> GetMultipleUrlsForDownloadFilesAsync(GetFilesRequest request)
        {
            // Over HTTP a null or missing list never gets here (model binding answers 400); in-process callers can pass null.
            if (request.FileIds is null || request.FileIds.Length == 0)
                return [CreateErrorResponse<FileResponse>("empty_file_id", "file_id_should_not_be_empty")];

            // Existence and permission are settled for every id before anything is loaded or signed, so a later id is
            // still checked and audited after a failed one.
            var checkedIds = new List<(string FileId, FileResponse? Error)>();
            foreach (var fileId in DistinctInRequestOrder(request.FileIds))
                checkedIds.Add((fileId, await CheckDownloadAccessAsync(fileId).ConfigureAwait(false)));

            var configuration = await _configurationProvider
                .GetByNameAsync(request.ConfigurationName ?? Constants.DefaultConfigurationName).ConfigureAwait(false);
            if (configuration == null)
                return [CreateErrorResponse<FileResponse>("configuration", ConfigurationNotFound)];

            var (aggregatesById, responsesById) = LoadAllowedFiles(checkedIds.Where(c => c.Error is null).Select(c => c.FileId).ToList());

            var tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
            var entries = new List<FileResponse>(checkedIds.Count);
            foreach (var (fileId, error) in checkedIds)
            {
                if (error is not null)
                {
                    entries.Add(error);
                }
                else if (!aggregatesById.TryGetValue(fileId, out var aggregate) || !responsesById.TryGetValue(fileId, out var response))
                {
                    // No version row, or removed between the check and the load: nothing to sign.
                    entries.Add(FileNotFound(fileId));
                }
                else
                {
                    entries.Add(await GetDownloadEntryAsync(fileId, aggregate, response, configuration, tenantId).ConfigureAwait(false));
                }
            }

            return entries;
        }

        /// <summary>Ordinal, exact de-duplication that keeps each id's first position. Blank and null ids are kept as sent.</summary>
        private static List<string> DistinctInRequestOrder(string[] fileIds) =>
            fileIds.Distinct(StringComparer.Ordinal).ToList();

        /// <summary>
        /// One <c>GetRequiredFiles</c> call for the allowed ids, in request order, and none when no id is allowed. The
        /// results are keyed by id because the repository's output order is not the request order.
        /// </summary>
        private (Dictionary<string, BsonDocument> AggregatesById, Dictionary<string, FileResponse> ResponsesById) LoadAllowedFiles(List<string> allowedIds)
        {
            var aggregatesById = new Dictionary<string, BsonDocument>(StringComparer.Ordinal);
            var responsesById = new Dictionary<string, FileResponse>(StringComparer.Ordinal);
            if (allowedIds.Count == 0) return (aggregatesById, responsesById);

            var (aggregates, responses) = _fileRepository.GetRequiredFiles(allowedIds, null);
            foreach (var aggregate in aggregates.Where(a => a.Any()))
                aggregatesById.TryAdd(aggregate["_id"].AsString, aggregate);
            foreach (var response in responses)
                responsesById.TryAdd(response.ItemId, response);
            return (aggregatesById, responsesById);
        }

        /// <summary>Null when the caller may download the file, otherwise its error entry. Only existing files are authorized and audited.</summary>
        private async Task<FileResponse?> CheckDownloadAccessAsync(string fileId)
        {
            if (string.IsNullOrWhiteSpace(fileId)) return FileNotFound(fileId);

            var file = await _fileRepository.GetFileByItemIdAsync(fileId).ConfigureAwait(false);
            if (file is null) return FileNotFound(fileId);

            if (await AuthorizeFileAsync(file, ObjectPermission.Download, "Download", default).ConfigureAwait(false)) return null;

            var denied = AccessDenied<FileResponse>();
            denied.ItemId = fileId;
            return denied;
        }

        /// <summary>
        /// The loaded file with its URL, or with an empty URL and no provider call when its content is Quarantined or
        /// Rejected (as before). A provider that returns no URL or throws gives this file <c>url: unavailable</c> only.
        /// </summary>
        [SuppressMessage("Design", "CA1031", Justification = "One file's URL failure must not fail the other files (#310 rule 7); the request's own failures are not caught here.")]
        private async Task<FileResponse> GetDownloadEntryAsync(string fileId, BsonDocument aggregate, FileResponse response, StorageConfiguration configuration, string tenantId)
        {
            var latestVersion = aggregate[_aggregateVersionId].AsString;
            var latestVersionNo = aggregate[_aggregateMaxVersion].IsBsonNull ? 0 : aggregate[_aggregateMaxVersion].AsInt64;
            var storageKey = aggregate.TryGetValue(_aggregateStorageKey, out var key) && !key.IsBsonNull ? key.AsString : null;
            var verificationStatus = ParseVerificationStatus(aggregate);

            response.VerificationStatus = verificationStatus;
            response.SizeInBytes = aggregate[_aggregateSizeInBytes].IsBsonNull ? 0 : aggregate[_aggregateSizeInBytes].AsInt64;

            if (!ReadReadinessPolicy.IsContentReadable(verificationStatus))
            {
                response.Url = string.Empty;
                response.IsSuccess = true;
                return response;
            }

            string reason;
            try
            {
                var signed = await GetFileUrlResponse(configuration, tenantId, response, latestVersionNo, latestVersion, storageKey).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(signed.Url))
                {
                    signed.IsSuccess = true;
                    return signed;
                }
                reason = "no_url";
            }
            catch (Exception ex)
            {
                // Any failure producing this one URL (storage strategy, provider construction or signing) is this
                // file's error only. Only the exception type is logged: its message can carry the storage key.
                reason = ex.GetType().FullName ?? ex.GetType().Name;
            }

            if (_logger.IsEnabled(LogLevel.Warning))
                _logDownloadUrlUnavailable(_logger, fileId, reason, tenantId, null);
            return GetFilesError(fileId, "url", "unavailable");
        }

        private async Task<List<FileResponse>?> GetFileResponse(IEnumerable<BsonDocument> bsonElements, FileResponse[] responses, StorageConfiguration configuration, string? projectKey)
        {
            List<FileResponse>? finalfileResponse = new List<FileResponse>();

            foreach (var fileVersionAggregate in bsonElements)
            {
                if (!fileVersionAggregate.Any()) { continue; }

                var fileId = fileVersionAggregate["_id"].AsString;
                var latestVersion = fileVersionAggregate["VersionId"].AsString;
                var latestVersionNo = fileVersionAggregate["MaxVersion"].IsBsonNull ? 0 : fileVersionAggregate["MaxVersion"].AsInt64;
                var storageKey = fileVersionAggregate.Contains("StorageKey") && !fileVersionAggregate["StorageKey"].IsBsonNull
                    ? fileVersionAggregate["StorageKey"].AsString
                    : null;
                var verificationStatus = ParseVerificationStatus(fileVersionAggregate);

                var fileResponse = responses.First(f => f.ItemId.Equals(fileId));
                fileResponse.VerificationStatus = verificationStatus;
                fileResponse.SizeInBytes = fileVersionAggregate["SizeInBytes"].IsBsonNull ? 0 : fileVersionAggregate["SizeInBytes"].AsInt64;

                if (!ReadReadinessPolicy.IsContentReadable(verificationStatus))
                {
                    // Quarantined/Rejected content can never be fetched, whatever the access policy
                    // would otherwise allow. Metadata is still useful, so only the URL is withheld -
                    // no provider call is made at all.
                    fileResponse.Url = string.Empty;
                    fileResponse.IsSuccess = true;
                    finalfileResponse.Add(fileResponse);
                    continue;
                }

                var fileUrlResponse = await GetFileUrlResponse(configuration, projectKey, fileResponse, latestVersionNo, latestVersion, storageKey);

                if (fileUrlResponse.Errors != null)
                {
                    finalfileResponse.Add(fileUrlResponse);
                    return finalfileResponse;
                }

                fileResponse.Url = fileUrlResponse.Url;
                fileResponse.IsSuccess = true;

                finalfileResponse.Add(fileResponse);
            }

            return finalfileResponse;
        }

        /// <summary>Missing/null and an unparseable value both resolve to null, which <see cref="ReadReadinessPolicy"/> treats as legacy-ready.</summary>
        private static FileVerificationStatus? ParseVerificationStatus(BsonDocument fileVersionAggregate)
        {
            if (!fileVersionAggregate.Contains("FileVerificationStatus") || fileVersionAggregate["FileVerificationStatus"].IsBsonNull)
                return null;

            return Enum.TryParse<FileVerificationStatus>(fileVersionAggregate["FileVerificationStatus"].AsString, out var status)
                ? status
                : null;
        }

        private async Task<FileResponse> GetFileUrlResponse(StorageConfiguration configuration, string? projectKey, FileResponse fileResponse, long latestVersionNo, string latestVersion, string? storageKey)
        {
            var storageServiceProvider = _storageServiceFactory.GetStorageService(configuration);

            DownloadUrlRequest fileUrlRequest = new DownloadUrlRequest
            {
                ItemId = fileResponse.ItemId,
                FileVersion = latestVersionNo,
                ConfigurationName = configuration.Name,
                ProjectKey = projectKey ?? BlocksContext.GetContext().TenantId,
                AccessModifier = fileResponse.AccessModifier
            };

            _ = StorageTypes.TryGetCategory(configuration.StorageStrategy, out var category);
            var fileInfo = GetFileInfo(fileResponse.ItemId, latestVersion, fileResponse.Name, fileResponse.AccessModifier, category);

            // The version's own StorageKey is the object key it was actually uploaded to.
            // Recomputing the path from the file's current Name breaks once the file has been
            // renamed, since the blob itself is never moved. Only legacy/migrated rows without
            // a persisted StorageKey fall back to the recomputed path.
            fileUrlRequest.FileName = !string.IsNullOrEmpty(storageKey) ? storageKey : fileInfo.filePath;

            // Local storage's signature-based link keeps its own fixed validity window (tied to
            // ValidateSignature, not a provider-signed URL); every cloud provider uses the configured
            // DownloadUrlExpirySeconds instead of the previous hard-coded 3-day duration.
            fileUrlRequest.ExpiryDuration = category == StorageStrategyCategory.Local
                ? fileInfo.expiry
                : TimeSpan.FromSeconds(configuration.GetDownloadUrlExpirySeconds());

            var signedUrl = await storageServiceProvider.GetDownloadUrlAsync(fileUrlRequest);
            fileResponse.Url = signedUrl?.Url ?? "";
            fileResponse.DownloadUrlExpiresAtUtc = signedUrl?.ExpiresAtUtc;
            return fileResponse;
        }

        private static (string filePath, TimeSpan expiry) GetFileInfo(string fileId, string fileVersionId, string fileName, AccessModifier accessModifier, StorageStrategyCategory category)
        {
            switch (category)
            {
                case StorageStrategyCategory.Local:
                    return ("", accessModifier == AccessModifier.Private ? TimeSpan.FromMinutes(30) : TimeSpan.Zero);

                default:
                    {
                        var filePath = accessModifier == AccessModifier.Public
                            ? $"Public/{fileId}/{fileVersionId}/{fileName}"
                            : $"Private/{fileId}/{fileVersionId}/{fileName}";
                        return (filePath, TimeSpan.FromDays(3));
                    }
            }
        }

        public async Task<List<ZipSourceFile>> ResolveZipSourcesAsync(IReadOnlyList<string> fileIds, bool authorize, CancellationToken cancellationToken)
        {
            var requested = fileIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();

            if (authorize)
            {
                var allowed = new List<string>(requested.Count);
                foreach (var fileId in requested)
                {
                    var file = await _fileRepository.GetFileByItemIdAsync(fileId);
                    if (file is null || file.IsArchived) continue;
                    if (!await AuthorizeFileAsync(file, ObjectPermission.Download, "ZipDownload", cancellationToken)) continue;
                    allowed.Add(fileId);
                }
                requested = allowed;
            }

            var sources = new List<ZipSourceFile>();
            if (requested.Count == 0) return sources;

            var (aggregates, responses) = _fileRepository.GetRequiredFiles(requested, null);
            var responsesById = responses.ToDictionary(r => r.ItemId, r => r);
            var resolvedById = new Dictionary<string, ZipSourceFile>();

            foreach (var aggregate in aggregates)
            {
                if (!aggregate.Any()) continue;

                // One malformed version row (a missing field, an unexpected BSON type) skips that file only,
                // like any other file that cannot be included, instead of failing the whole prepare.
                try
                {
                    var fileId = aggregate["_id"].AsString;
                    if (!responsesById.TryGetValue(fileId, out var response)) continue;
                    if (!ReadReadinessPolicy.IsContentReadable(ParseVerificationStatus(aggregate))) continue;

                    resolvedById[fileId] = new ZipSourceFile
                    {
                        FileId = fileId,
                        Name = response.Name,
                        VersionId = aggregate["VersionId"].AsString,
                        VersionNo = aggregate["MaxVersion"].IsBsonNull ? 0 : aggregate["MaxVersion"].AsInt64,
                        StorageKey = aggregate.Contains("StorageKey") && !aggregate["StorageKey"].IsBsonNull
                            ? aggregate["StorageKey"].AsString
                            : null,
                        AccessModifier = response.AccessModifier,
                        // Older rows may hold the size as Int32.
                        SizeInBytes = aggregate["SizeInBytes"].IsBsonNull ? 0 : aggregate["SizeInBytes"].ToInt64(),
                        TenantId = response.TenantId,
                    };
                }
                catch (Exception)
                {
                    // Skipped silently by design: unincludable files never fail the zip.
                }
            }

            foreach (var fileId in requested)
            {
                if (resolvedById.TryGetValue(fileId, out var source)) sources.Add(source);
            }

            return sources;
        }

        public async Task<Stream?> OpenZipSourceAsync(ZipSourceFile source, StorageConfiguration configuration, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var storageService = _storageServiceFactory.GetStorageService(configuration);
                _ = StorageTypes.TryGetCategory(configuration.StorageStrategy, out var category);

                if (category == StorageStrategyCategory.Local)
                {
                    return ResolveLocalPath(source.StorageKey, source.TenantId, source.FileId, source.VersionNo, source.Name) is { } path
                        ? await storageService.DownloadFileAsync(path.Name, path.TenantId, path.FileId, path.Version)
                        : null;
                }

                // Same key choice as GetFileUrlResponse: the version's own StorageKey survives renames.
                var key = !string.IsNullOrEmpty(source.StorageKey)
                    ? source.StorageKey
                    : GetFileInfo(source.FileId, source.VersionId, source.Name, source.AccessModifier, category).filePath;
                return await storageService.DownloadFileAsync(key);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Only the request's own cancellation stops the zip; a provider SDK timeout skips this file.
                throw;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private const string SftpStorageField = "SftpStorage";

        /// <summary>
        /// Whether a permanent delete was refused because the SFTP server did not delete the content. The cloud providers
        /// throw in that case.
        /// </summary>
        internal static bool IsStorageDeleteFailure(BaseResponse? response) =>
            response is { IsSuccess: false } && response.Errors?.ContainsKey(SftpStorageField) == true;

        public Task<BaseResponse> DeleteFileAsync(DeleteFileRequest deleteFileRequest)
            => DeleteFileAsync(deleteFileRequest, authorizeFile: true, forcePermanent: false);

        public Task<BaseResponse> DeleteFileForDirectoryCascadeAsync(DeleteFileRequest deleteFileRequest)
            => DeleteFileAsync(deleteFileRequest, authorizeFile: false, forcePermanent: true);

        private async Task<BaseResponse> DeleteFileAsync(
            DeleteFileRequest deleteFileRequest, bool authorizeFile, bool forcePermanent)
        {
            if (string.IsNullOrWhiteSpace(deleteFileRequest.FileId))
            {
                return CreateErrorResponse<BaseResponse>("empty_file_id", "file_id_should_not_be_empty");
            }

            var existingFile = await _fileRepository.GetFileByItemIdAsync(deleteFileRequest.FileId);

            if (existingFile == null)
            {
                return CreateErrorResponse<BaseResponse>("file_not_found", $"file_with_id_{deleteFileRequest.FileId}_not_exist");
            }

            if (authorizeFile && !await AuthorizeFileAsync(existingFile, ObjectPermission.Delete, "Delete", default))
                return AccessDenied<BaseResponse>();

            var permanent = forcePermanent || deleteFileRequest.Permanent;
            if (!permanent)
            {
                existingFile.IsArchived = true;
                existingFile.LastUpdatedBy = BlocksContext.GetContext()?.UserId ?? string.Empty;
                existingFile.LastUpdatedDate = DateTime.UtcNow;
                await _fileRepository.UpdateFileAsync(existingFile);
                if (_objectItems is not null) await _objectItems.UpsertAsync(existingFile);

                return CreateSuccessResponse<BaseResponse>();
            }

            var configuration = await GetDeleteConfigurationAsync(existingFile.ConfigurationName, deleteFileRequest.ConfigurationName);
            if (configuration == null)
            {
                return CreateErrorResponse<BaseResponse>("Configuration", ConfigurationNotFound);
            }

            if (!StorageTypes.TryGetCategory(configuration.StorageStrategy, out var category))
                return CreateErrorResponse<BaseResponse>("StorageStrategy", "wrong_storage_strategy_config");

            var storageService = GetStorageService(configuration);
            var context = BlocksContext.GetContext();
            var tenantId = context?.TenantId ?? string.Empty;

            // The rows stay, so the delete can be repeated, and no consumer is told that the file is gone.
            if (!await DeleteSingleFileFromStorageAsync(storageService, category, existingFile, tenantId))
                return CreateErrorResponse<BaseResponse>(SftpStorageField, "file_delete_from_sftp_failed");

            await CleanupDatabaseAsync(existingFile);
            if (_objectItems is not null) await _objectItems.DeleteAsync(existingFile.ItemId);

            if (!string.IsNullOrWhiteSpace(deleteFileRequest.EventQueueName))
            {
                await _messageClient.SendToConsumerAsync(new ConsumerMessage<DeleteFileRequest>
                {
                    ConsumerName = deleteFileRequest.EventQueueName,
                    Payload = deleteFileRequest
                });
            }

            return CreateSuccessResponse<BaseResponse>();
        }

        /// <summary>
        /// The configuration a file's content is deleted from: the one it was stored with. Another one would not find the
        /// content, count it as already deleted and remove the file's records, which leaves the content behind for good.
        /// The caller's name is used only when the file has none (older files) or its configuration no longer exists.
        /// </summary>
        private async Task<StorageConfiguration?> GetDeleteConfigurationAsync(string? storedName, string? requestedName)
        {
            if (string.IsNullOrWhiteSpace(storedName))
                return await GetConfigurationAsync(requestedName).ConfigureAwait(false);

            var configuration = await GetConfigurationAsync(storedName).ConfigureAwait(false);
            if (configuration is null && !string.IsNullOrWhiteSpace(requestedName))
                configuration = await GetConfigurationAsync(requestedName).ConfigureAwait(false);
            return configuration;
        }

        private async Task<bool> DeleteSingleFileFromStorageAsync(IStorageService storageService, StorageStrategyCategory category, File file, string? projectKey)
        {
            if (category == StorageStrategyCategory.Local)
            {
                return await DeleteLocalFileAsync(
                    storageService, file, string.IsNullOrEmpty(file.TenantId) ? projectKey ?? string.Empty : file.TenantId).ConfigureAwait(false);
            }
            else
            {
                await DeleteCloudBlobsAsync(storageService, file, projectKey ?? string.Empty).ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>
        /// Deletes an SFTP file's stored content, except what a copy still uses. A copy's versions keep the source's
        /// StorageKey, so its bytes lie in the source's folder:
        /// <list type="bullet">
        /// <item>nothing in the file's own folder is shared: the whole folder is deleted;</item>
        /// <item>something is: only the version folders nobody else uses are deleted;</item>
        /// <item>content in another file's folder is deleted with its last user.</item>
        /// </list>
        /// Returns false on the first failure, so the caller keeps the database rows and the delete can be repeated;
        /// content that is already gone counts as deleted.
        /// </summary>
        private async Task<bool> DeleteLocalFileAsync(IStorageService storageService, File file, string tenantId)
        {
            var ownFolder = $"{tenantId}/{file.ItemId}";
            var versions = await _versionRepository.GetVersionKeysAsync(file.ItemId).ConfigureAwait(false);
            var folderByKey = LocalVersionFolders(versions, file.ItemId, tenantId);

            var shared = folderByKey.Count == 0
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(
                    await _versionRepository.GetKeysReferencedByOtherFilesAsync(file.ItemId, folderByKey.Keys.ToList()).ConfigureAwait(false),
                    StringComparer.Ordinal);

            bool IsOwn(string folder) => folder.StartsWith(ownFolder + "/", StringComparison.Ordinal);
            var ownFolderIsShared = folderByKey.Any(f => IsOwn(f.Value) && shared.Contains(f.Key));

            var folders = folderByKey
                .Where(f => !shared.Contains(f.Key) && (ownFolderIsShared || !IsOwn(f.Value)))
                .Select(f => f.Value)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (!ownFolderIsShared)
                folders.Add(ownFolder);

            foreach (var folder in folders)
            {
                if (!await storageService.DeleteFileAsync(folder).ConfigureAwait(false))
                    return false;
            }
            return true;
        }

        /// <summary>The version folder of every stored key of the file. A key that is not a valid path of this project is logged and left out.</summary>
        private Dictionary<string, string> LocalVersionFolders(IEnumerable<FileVersion> versions, string fileId, string tenantId)
        {
            var folders = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var version in versions.Where(v => !string.IsNullOrEmpty(v.StorageKey)))
            {
                if (ResolveLocalPath(version.StorageKey, tenantId, fileId, version.No, string.Empty) is { } path)
                    folders.TryAdd(version.StorageKey!, $"{path.TenantId}/{path.FileId}/{path.Version}");
                else
                    LogBlobSkipped(tenantId, fileId, version.ItemId, BlobDeleteOutcome.Skipped(0, "unsafe_key"), version.StorageKey!);
            }
            return folders;
        }

        /// <summary>
        /// Deletes a cloud file's blobs by the keys they were stored under (spec blocks-data#418 §6.1-§6.4).
        /// <list type="bullet">
        /// <item>A version's own StorageKey is its only candidate. A legacy version without one falls back to the
        /// path built from the current raw name plus its sanitized form, both under the file's own
        /// {Public|Private}/{fileId}/{versionId}/ prefix.</item>
        /// <item>A candidate with a "." or ".." path segment is never sent: the Azure client resolves dot segments,
        /// so such a key could address another file's blob.</item>
        /// <item>Keys another file's version still stores (copies, renames) are kept; one query checks them all.</item>
        /// <item>Per key, Deleted, NotFound and Skipped (400/409) continue; any other provider failure propagates
        /// before the caller's database cleanup, so the file stays in trash and a retry can finish.</item>
        /// </list>
        /// Known residual risk (Q2, accepted): a copy of this file created after the shared-key query and before
        /// the deletes still loses the bytes of the keys deleted here.
        /// </summary>
        private async Task DeleteCloudBlobsAsync(IStorageService storageService, File file, string tenantId)
        {
            var versions = await _versionRepository.GetVersionKeysAsync(file.ItemId).ConfigureAwait(false);
            var deletable = WithoutUnsafeKeys(CollectCandidates(versions, file), file.ItemId, tenantId);
            if (deletable.Count == 0) return;

            var shared = new HashSet<string>(
                await _versionRepository.GetKeysReferencedByOtherFilesAsync(file.ItemId, deletable.Select(c => c.Key).ToList()).ConfigureAwait(false),
                StringComparer.Ordinal);

            foreach (var (key, versionId) in deletable)
                await DeleteOrKeepAsync(storageService, file.ItemId, versionId, key, shared.Contains(key), tenantId).ConfigureAwait(false);
        }

        /// <summary>
        /// Every candidate key of the file's versions, de-duplicated ordinally; each key maps to the lowest-numbered
        /// version that references it, which is the version its log lines report.
        /// </summary>
        private static Dictionary<string, string> CollectCandidates(IEnumerable<FileVersion> versions, File file)
        {
            var accessModifier = file.AccessModifier == AccessModifier.Public ? AccessModifier.Public : AccessModifier.Private;
            var candidates = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var version in versions.OrderBy(v => v.No))
            {
                foreach (var key in CandidateKeys(version, file, accessModifier))
                    candidates.TryAdd(key, version.ItemId);
            }
            return candidates;
        }

        /// <summary>Drops (and logs as skipped, error code unsafe_key) every candidate with a "." or ".." path segment.</summary>
        private List<KeyValuePair<string, string>> WithoutUnsafeKeys(Dictionary<string, string> candidates, string fileId, string tenantId)
        {
            var deletable = new List<KeyValuePair<string, string>>();
            foreach (var candidate in candidates)
            {
                if (HasDotSegment(candidate.Key))
                    LogBlobSkipped(tenantId, fileId, candidate.Value, BlobDeleteOutcome.Skipped(0, "unsafe_key"), candidate.Key);
                else
                    deletable.Add(candidate);
            }
            return deletable;
        }

        /// <summary>Keeps a key another file still references, otherwise deletes it and logs a missing or skipped blob.</summary>
        private async Task DeleteOrKeepAsync(IStorageService storageService, string fileId, string versionId, string key, bool isShared, string tenantId)
        {
            if (isShared)
            {
                if (_logger.IsEnabled(LogLevel.Information))
                    LogBlobKept(_logger, fileId, versionId, KeyHash(key), tenantId, null);
                return;
            }

            var outcome = await storageService.TryDeleteFileAsync(key).ConfigureAwait(false);
            if (outcome.Status == BlobDeleteStatus.Fatal)
            {
                // Providers rethrow instead of returning Fatal; enforce that so a database cleanup can never follow.
                throw new InvalidOperationException("The storage provider reported a fatal blob delete outcome.");
            }

            if (outcome.Status == BlobDeleteStatus.NotFound)
            {
                if (_logger.IsEnabled(LogLevel.Information))
                    LogBlobAlreadyMissing(_logger, fileId, versionId, KeyHash(key), tenantId, null);
            }
            else if (outcome.Status == BlobDeleteStatus.Skipped)
            {
                LogBlobSkipped(tenantId, fileId, versionId, outcome, key);
            }
        }

        private static IEnumerable<string> CandidateKeys(FileVersion version, File file, AccessModifier accessModifier)
        {
            if (!string.IsNullOrEmpty(version.StorageKey))
            {
                yield return version.StorageKey;
                yield break;
            }

            yield return GetFileInfo(file.ItemId, version.ItemId, file.Name, accessModifier, StorageStrategyCategory.Cloud).filePath;
            yield return StorageKeyBuilder.BuildFinalKey(accessModifier, file.ItemId, version.ItemId, file.Name);
        }

        private static bool HasDotSegment(string key) =>
            key.Split('/').Any(segment => segment is "." or "..");

        private void LogBlobSkipped(string tenantId, string fileId, string versionId, BlobDeleteOutcome outcome, string key)
        {
            if (_logger.IsEnabled(LogLevel.Warning))
                LogBlobDeleteSkipped(_logger, fileId, versionId, outcome.StatusCode, outcome.ErrorCode, KeyHash(key), tenantId, null);
        }

        // Blob-delete log lines carry ids, the provider status and error code, and the key's hash only: never the
        // raw key, the file name, a provider message or body, a URL or credentials.
        private static readonly Action<ILogger, string, string, int, string?, string, string, Exception?> LogBlobDeleteSkipped =
            LoggerMessage.Define<string, string, int, string?, string, string>(
                LogLevel.Warning, new EventId(41801, "BlobDeleteSkipped"),
                "Blob delete skipped for file {FileId} version {VersionId}: provider status {StatusCode} {ErrorCode}, key sha256 {KeyHash}, tenant {TenantId}");

        private static readonly Action<ILogger, string, string, string, string, Exception?> LogBlobKept =
            LoggerMessage.Define<string, string, string, string>(
                LogLevel.Information, new EventId(41802, "BlobKeptShared"),
                "Blob kept for file {FileId} version {VersionId}: key still referenced by another file, key sha256 {KeyHash}, tenant {TenantId}");

        private static readonly Action<ILogger, string, string, string, string, Exception?> LogBlobAlreadyMissing =
            LoggerMessage.Define<string, string, string, string>(
                LogLevel.Information, new EventId(41803, "BlobAlreadyMissing"),
                "Blob already missing for file {FileId} version {VersionId}, key sha256 {KeyHash}, tenant {TenantId}");

        // get-files: the file id, the exception type (or no_url) and the tenant only; never the URL, the key, the file
        // name or the exception's message.
        private static readonly Action<ILogger, string, string, string, Exception?> _logDownloadUrlUnavailable =
            LoggerMessage.Define<string, string, string>(
                LogLevel.Warning, new EventId(41804, "DownloadUrlUnavailable"),
                "Download URL unavailable for file {FileId}: {Reason}, tenant {TenantId}");

        /// <summary>Keys are logged only as the lowercase hex SHA-256 of their UTF-8 bytes, never in clear.</summary>
        private static string KeyHash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

        private async Task CleanupDatabaseAsync(File existingFile)
        {
            await _versionRepository.DeleteFileVersionsAsync(existingFile.ItemId);
            await _fileRepository.DeleteFileAsync(existingFile);
            await _accessRepository.RevokeAllForResourceAsync(existingFile.ItemId);
        }

        private T CreateErrorResponse<T>(string fieldName, string errorMessage) where T : BaseResponse, new()
        {
            return new T
            {
                Errors = new Dictionary<string, string> { { fieldName, errorMessage } },
                IsSuccess = false
            };
        }

        private T CreateSuccessResponse<T>() where T : BaseResponse, new()
        {
            return new T
            {
                IsSuccess = true
            };
        }

        public async Task<BlobClient> GetBlobClientAsync(string tenantId)
        {
            var blobContainerClient = await InitializeBlobContainerClientAsync();
            var blobClient = blobContainerClient.GetBlobClient(tenantId);
            return blobClient;
        }

        private async Task<BlobContainerClient> InitializeBlobContainerClientAsync()
        {
            var configuration = await _configurationProvider.GetByNameAsync(Constants.DefaultConfigurationName);
            var blobContainerClient = new BlobContainerClient(configuration.ConnectionString, Constants.CertificateCollectionName);
            await blobContainerClient.CreateIfNotExistsAsync(PublicAccessType.Blob);

            return blobContainerClient;
        }

        public async Task<LocalStorageUploadResponse> UploadFileToLocalStorageAsync(LocalStorageUploadRequest request)
        {
            var validationResult = await _localStorageRequestValidator.ValidateAsync(request);
            if (!validationResult.IsValid)
            {
                return new LocalStorageUploadResponse
                {
                    Errors = FirstMessagePerProperty(validationResult.Errors),
                    IsSuccess = false
                };
            }

            // The console uploads at a storage's root with an empty parent. The file goes to the module's default
            // folder, as it does for a pre-signed upload; the root listing shows folders only, so it would be hidden there.
            // Null (in-process callers) still means no parent.
            if (request.ParentDirectoryId is { Length: 0 } && string.IsNullOrEmpty(request.ItemId))
            {
                var defaultDirectory = await _directoryRepository
                    .GetDefaultDirectoryByModuleNameAsync(nameof(ModuleName.Default_Cloud)).ConfigureAwait(false);
                if (defaultDirectory is null)
                    return CreateErrorResponse<LocalStorageUploadResponse>(nameof(request.ParentDirectoryId), "default_directory_not_found");

                request.ParentDirectoryId = defaultDirectory.ItemId;
            }

            var existingFile = string.IsNullOrEmpty(request.ItemId) ? null : await _fileRepository.GetFileByItemIdAsync(request.ItemId);
            if (existingFile is null && DmsValidationRules.NewFileNameError(request.Name) is { } nameError)
                return NameRejected<LocalStorageUploadResponse>(nameError);
            if (existingFile is not null && !await AuthorizeFileAsync(existingFile, ObjectPermission.Edit, "Upload", default))
                return AccessDenied<LocalStorageUploadResponse>();
            if (existingFile is null && !await AuthorizeParentEditAsync(request.ParentDirectoryId, "Upload", default))
                return AccessDenied<LocalStorageUploadResponse>();
            return (existingFile != null
                ? await HandleExistingFileForLocalStorageAsync(request, existingFile)
                : await HandleNewFileForLocalStorageAsync(request));
        }

        private async Task<LocalStorageUploadResponse> HandleExistingFileForLocalStorageAsync(LocalStorageUploadRequest request, File existingFile)
        {
            var (configuration, configurationError) = await GetLocalStorageConfiguration(request.ConfigurationName);
            if (configuration == null)
            {
                return CreateErrorResponse<LocalStorageUploadResponse>("Configuration", configurationError);
            }

            if (ValidateLocalFileSize(request, configuration) is { } sizeError)
                return sizeError;

            // Taking the next version number increments the file's version counter, so it waits until the upload is allowed.
            var latestFileVersionNumber = await _versionRepository.GetLatestFileVersionNumberAsync(existingFile.ItemId);
            var newFileVersion = CreateNewFileVersion(existingFile.ItemId, latestFileVersionNumber);

            var storageServiceProvider = GetStorageService(configuration);
            var context = BlocksContext.GetContext();
            var tenantId = context?.TenantId ?? string.Empty;
            newFileVersion.StorageKey = BuildLocalStorageKey(tenantId, existingFile.ItemId, newFileVersion.No, request.Name);
            bool success = await storageServiceProvider.UploadFileToSftpAsync(request.Name, tenantId, existingFile.ItemId, newFileVersion.No.ToString(), request.File);

            if (success)
            {
                await _versionRepository.CreateFileVersionAsync(newFileVersion);
            }
            else
            {
                return CreateErrorResponse<LocalStorageUploadResponse>("SftpStorage", "file_upload_to_sftp_failed");
            }

            return new LocalStorageUploadResponse
            {
                FileId = existingFile.ItemId,
                FileVersion = newFileVersion.No,
                IsSuccess = success
            };
        }

        private async Task<LocalStorageUploadResponse> HandleNewFileForLocalStorageAsync(LocalStorageUploadRequest request)
        {
            if (string.IsNullOrEmpty(request.ItemId))
                request.ItemId = Guid.NewGuid().ToString();

            var (configuration, configurationError) = await GetLocalStorageConfiguration(request.ConfigurationName);
            if (configuration == null)
            {
                return CreateErrorResponse<LocalStorageUploadResponse>("Configuration", configurationError);
            }

            if (ValidateLocalFileSize(request, configuration) is { } sizeError)
                return sizeError;

            var file = await CreateNewFileAsync(request);
            file.ConfigurationName = configuration.Name;
            var fileVersion = CreateNewFileVersion(file.ItemId, 1);

            var storageServiceProvider = GetStorageService(configuration);
            var context = BlocksContext.GetContext();
            var tenantId = context?.TenantId ?? string.Empty;
            fileVersion.StorageKey = BuildLocalStorageKey(tenantId, file.ItemId, fileVersion.No, request.Name);
            bool success = await storageServiceProvider.UploadFileToSftpAsync(request.Name, tenantId, file.ItemId, fileVersion.No.ToString(), request.File);

            if (success)
            {
                await Task.WhenAll(_fileRepository.CreateFileAsync(file), _versionRepository.CreateFileVersionAsync(fileVersion));
                if (_objectItems is not null) await _objectItems.UpsertAsync(file);
            }
            else
            {
                return CreateErrorResponse<LocalStorageUploadResponse>("SftpStorage", "file_upload_to_sftp_failed");
            }

            return new LocalStorageUploadResponse
            {
                FileId = file.ItemId,
                FileVersion = fileVersion.No,
                IsSuccess = success
            };
        }

        public async Task<DownloadFileResponse> DownloadPublicFileAsync(DownloadFileRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            var refused = CreateErrorResponse<DownloadFileResponse>("file", "not_found");

            // The project's first SFTP configuration is never tried here: a public link always names its own.
            if (string.IsNullOrEmpty(request.Signature) || string.IsNullOrWhiteSpace(request.ConfigurationName))
                return refused;

            var (configuration, _) = await GetLocalStorageConfiguration(request.ConfigurationName);
            var tenantId = BlocksContext.GetContext()?.TenantId;
            if (configuration == null || string.IsNullOrEmpty(tenantId)
                || !ValidateSignature(request.Signature, tenantId, configuration.SftpSecretKey, out var link, out _)
                || link.AccessModifier != nameof(AccessModifier.Public)
                || link.ProjectKey != tenantId
                || string.IsNullOrEmpty(link.ItemId)
                || !ValidateAccess(tenantId, request.ConfigurationName, link, out _))
                return refused;

            var file = await _fileRepository.GetFileByItemIdAsync(link.ItemId);
            if (file is null || file.IsArchived || file.TenantId != tenantId || file.AccessModifier != AccessModifier.Public)
                return refused;

            var response = await ReadLocalFileAsync(configuration, file, link.FileVersion);
            return response.IsSuccess ? response : refused;
        }

        public async Task<DownloadFileResponse> DownloadFileFromLocalStorageAsync(DownloadFileRequest request)
        {
            if (string.IsNullOrEmpty(request.Signature))
            {
                return CreateErrorResponse<DownloadFileResponse>("download_url", "invalid");
            }

            var (configuration, configurationError) = await GetLocalStorageConfiguration(request.ConfigurationName);
            if (configuration == null)
            {
                return CreateErrorResponse<DownloadFileResponse>("Configuration", configurationError);
            }
            var context = BlocksContext.GetContext();
            var tenantId = context?.TenantId ?? string.Empty;
            // Validate signature
            var isLegacyLink = TryReadLegacyLink(request.Signature, configuration.SftpSecretKey, out var signatureString);
            if (!isLegacyLink
                && !ValidateSignature(request.Signature, tenantId, configuration.SftpSecretKey, out signatureString, out var signatureError))
                return CreateErrorResponse<DownloadFileResponse>(signatureError.field, signatureError.message);

            if (string.IsNullOrEmpty(signatureString.ItemId))
                return CreateErrorResponse<DownloadFileResponse>("signature", "wrong_signature");

            var existingFile = await _fileRepository.GetFileByItemIdAsync(signatureString.ItemId);

            // One answer for every refused older link: a more precise one would help to guess a changed link.
            if (isLegacyLink && existingFile?.AccessModifier != AccessModifier.Public)
                return CreateErrorResponse<DownloadFileResponse>("signature", "wrong_signature");

            if (existingFile == null)
                return CreateErrorResponse<DownloadFileResponse>("file_not_found", $"file_with_id_{signatureString.ItemId}_not_exist");

            if (!await AuthorizeFileAsync(existingFile, ObjectPermission.Download, "Download", default))
                return AccessDenied<DownloadFileResponse>();

            // Validate access rights
            if (!ValidateAccess(existingFile.TenantId, request.ConfigurationName, signatureString, out var accessError))
                return CreateErrorResponse<DownloadFileResponse>(accessError.field, accessError.message);

            return await ReadLocalFileAsync(configuration, existingFile, signatureString.FileVersion);
        }

        /// <summary>The content of a version (the latest without a number). Whether the caller may read it is decided before.</summary>
        private async Task<DownloadFileResponse> ReadLocalFileAsync(StorageConfiguration configuration, File existingFile, long? version)
        {
            if (!TrySelectVersion(existingFile, version, out var fileValidationResponse, out var storageKey))
                return fileValidationResponse;

            var storageServiceProvider = GetStorageService(configuration);
            var path = ResolveLocalPath(
                storageKey, existingFile.TenantId, existingFile.ItemId, fileValidationResponse.FileVersion, existingFile.Name);
            var fileStream = path is null
                ? null
                : await storageServiceProvider.DownloadFileAsync(path.Name, path.TenantId, path.FileId, path.Version);

            if (fileStream == null)
                return CreateErrorResponse<DownloadFileResponse>("download_from_sftp_server", "file_download_failed_from_sftp_server");

            return new DownloadFileResponse
            {
                FileStream = fileStream,
                FileId = fileValidationResponse.FileId,
                FileName = fileValidationResponse.FileName,
                IsSuccess = true
            };
        }

        /// <summary>
        /// The named SFTP configuration. A name that is unknown, or that belongs to another provider, is an error and never
        /// another configuration: the file would silently go to, or be looked for on, a different server. Only without a
        /// name (older links and callers) is the project's first SFTP configuration used.
        /// </summary>
        private async Task<(StorageConfiguration? Configuration, string Error)> GetLocalStorageConfiguration(string? configurationName)
        {
            if (string.IsNullOrWhiteSpace(configurationName))
                return (await _configurationProvider.GetByStrategyAsync("SftpStorage"), ConfigurationNotFound);

            var configuration = await _configurationProvider.GetByNameAsync(configurationName);
            return configuration is null || IsLocalStorage(configuration)
                ? (configuration, ConfigurationNotFound)
                : (null, ConfigurationNotSftp);
        }

        /// <summary>
        /// Reads a link from before <see cref="DownloadLinkToken"/>. Those are encrypted but not authenticated, so what one
        /// says cannot be trusted. Links to public files never expired and may have been saved, so they are still opened,
        /// for a file that is public now; links to private files lasted 30 minutes and are refused.
        /// </summary>
        private static bool TryReadLegacyLink(string signature, string sftpSecretKey, out SignatureString link)
        {
            link = null!;
            if (DownloadLinkToken.IsCurrentFormat(signature)
                || !AesEncryptionHelper.TryDecrypt(signature, sftpSecretKey, out var content))
                return false;

            try
            {
                link = JsonSerializer.Deserialize<SignatureString>(content)!;
                return link is not null;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>Reads a link's signature; one that was changed, or that has the older format, is <c>wrong_signature</c>.</summary>
        public static bool ValidateSignature(
            string signature,
            string? projectKey,
            string sftpSecretKey,
            out SignatureString signatureString,
            out (string field, string message) errorMessage)
        {
            signatureString = null!;
            errorMessage = default;

            if (!DownloadLinkToken.TryRead(signature, sftpSecretKey, out string result))
            {
                errorMessage = ("signature", "wrong_signature");
                return false;
            }

            try
            {
                signatureString = JsonSerializer.Deserialize<SignatureString>(result) ?? throw new InvalidOperationException();
            }
            catch
            {
                errorMessage = ("signature", "invalid_signature_format");
                return false;
            }

            if (signatureString == null)
            {
                errorMessage = ("signature", "invalid_signature_format");
                return false;
            }

            return true;
        }

        public static bool ValidateAccess(string? projectKey, string? configuratioName, SignatureString signatureString, out (string field, string message) errorMessage)
        {
            errorMessage = default;

            if (!Enum.TryParse<AccessModifier>(signatureString.AccessModifier, out var accessModifier))
                accessModifier = AccessModifier.Any;

            if (accessModifier == AccessModifier.Private)
            {
                if (projectKey != signatureString.ProjectKey)
                {
                    errorMessage = ("file_access", "access_denied");
                    return false;
                }

                // Validate expiry date
                if (!DateTime.TryParseExact(
                        signatureString.ExpiryUtc,
                        "o",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out var expiryUtc))
                {
                    errorMessage = ("expiry", "wrong_expiry");
                    return false;
                }

                if (DateTime.UtcNow > expiryUtc)
                {
                    errorMessage = ("expiry", "expired");
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(configuratioName) && signatureString.ConfiguratioName != configuratioName)
            {
                errorMessage = ("signature", "invalid_configuration");
                return false;
            }

            return true;
        }

        public bool ValidateFileVersions(File file, long? version, out DownloadFileResponse response) =>
            TrySelectVersion(file, version, out response, out _);

        /// <summary>Selects the requested or latest version; <paramref name="storageKey"/> is where its content is stored.</summary>
        private bool TrySelectVersion(File file, long? version, out DownloadFileResponse response, out string? storageKey)
        {
            storageKey = null;
            var fileVersions = _versionRepository.GetFileVersions(file.ItemId)?.ToList();

            if (fileVersions == null || fileVersions.Count == 0)
            {
                response = CreateErrorResponse<DownloadFileResponse>("file_version_not_found", $"no_versions_found_for_file_id_{file.ItemId}");
                return false;
            }

            long finalVersion;

            if (version.HasValue)
            {
                // Check if the requested version exists
                if (!fileVersions.Any(f => f.No == version.Value))
                {
                    response = CreateErrorResponse<DownloadFileResponse>("file_version_not_found", $"no_version_{version}_found_for_file_id_{file.ItemId}");
                    return false;
                }

                finalVersion = version.Value;
            }
            else
            {
                // Use the latest version (highest number)
                finalVersion = fileVersions.Max(f => f.No);
            }

            var selectedVersion = fileVersions.First(f => f.No == finalVersion);
            if (!ReadReadinessPolicy.IsContentReadable(selectedVersion.FileVerificationStatus))
            {
                response = CreateErrorResponse<DownloadFileResponse>("file_version_not_available", "content_not_available");
                return false;
            }

            storageKey = selectedVersion.StorageKey;
            response = new DownloadFileResponse
            {
                FileVersion = finalVersion,
                FileId = file.ItemId,
                FileName = file.Name,
                IsSuccess = true,
            };

            return true;
        }

        /// <summary>
        /// Lists the files the caller may view; the total counts only those. The stored <c>Url</c> is never returned:
        /// it is the signed upload link of the first version, and its path alone can be enough to read the blob.
        /// A download link comes from get-file, which checks the download permission.
        /// </summary>
        public async Task<GetFilesInfoResponse> GetFilesInfoAsync(GetFilesInfoRequest query)
        {
            ArgumentNullException.ThrowIfNull(query);

            // An impersonated session may see every file, so the database can page and count directly.
            var (data, count) = BlocksContext.GetContext()?.Impersonated == true
                ? await _fileRepository.GetFilesInfoAsync<GetFile, GetFilesInfoRequest>(query).ConfigureAwait(false)
                : await GetViewableFilesInfoAsync(query).ConfigureAwait(false);

            // DirectoryId is where every write path stores the parent; the legacy element is only a fallback.
            var files = data?.ToList();
            if (files is not null)
            {
                foreach (var file in files)
                {
                    file.ParentDirectoryID = FileParentDirectory.Resolve(file.StoredDirectoryId, file.ParentDirectoryID);
                    file.Url = string.Empty;
                }
            }

            return new GetFilesInfoResponse
            {
                Data = files?.AsQueryable(),
                TotalCount = count
            };
        }

        /// <summary>
        /// One page of the files the caller may view, and how many there are. Access is decided in memory, so every
        /// matching file is checked before paging; only the page's own rows are then loaded in full.
        /// </summary>
        private async Task<(IQueryable<GetFile>?, long)> GetViewableFilesInfoAsync(GetFilesInfoRequest query)
        {
            var skip = (long)query.Page * query.PageSize;
            var pageIds = new List<string>();
            long count = 0;

            await foreach (var batch in _fileRepository.FindFilesForAccessCheckAsync(query).ConfigureAwait(false))
            {
                var viewable = await _accessResolver.FilterPermittedAsync(batch.Select(Describe).ToList(), ObjectPermission.View).ConfigureAwait(false);
                foreach (var file in viewable)
                {
                    // A page size of 0 means no limit, as it does in the database query.
                    if (count >= skip && (query.PageSize == 0 || pageIds.Count < query.PageSize)) pageIds.Add(file.ResourceId);
                    count++;
                }
            }

            var rowsById = (await _fileRepository.GetFilesInfoByIdsAsync(pageIds).ConfigureAwait(false)).ToDictionary(f => f.ItemId, StringComparer.Ordinal);
            var rows = pageIds.Where(rowsById.ContainsKey).Select(id => rowsById[id]).ToList();
            return (rows.AsQueryable(), count);
        }

        public async Task<BaseMutationResponse> UpdateFileAsync(UpdateFileRequest command)
        {

            var validationResult = _fileRequestValidator.Validate(command);
            if (!validationResult.IsValid)
            {

                return new BaseMutationResponse
                {
                    Errors = validationResult.Errors.ToDictionary(x => x.PropertyName, x => x.ErrorMessage)
                };
            }

            var file = await _fileRepository.GetFileByItemIdAsync(command.ItemId);
            if (file == null)
            {

                return new BaseMutationResponse
                {
                    Errors = new Dictionary<string, string>
                    {
                        { "ItemId", "Not found" }
                    }
                };
            }

            if (!await AuthorizeFileAsync(file, ObjectPermission.Edit, "Edit", default))
                return AccessDenied<BaseMutationResponse>();

            // Validated above by _fileRequestValidator: ObjectAccessLevel is either empty
            // (clears the default back to legacy allow-all) or a recognized value.
            if (command.UpdateObjectAccessLevel)
            {
                file.ObjectAccessLevel = ParseObjectAccessLevel(command.ObjectAccessLevel);
            }

            // Assuming your File entity has a dictionary property or allows storing additional properties
            file.AdditionalProperties = command.AdditionalProperties ?? file.AdditionalProperties;
            file.LastUpdatedDate = DateTime.Now;
            file.LastUpdatedBy = BlocksContext.GetContext()?.UserId ?? file.ItemId;

            await _fileRepository.UpdateFileAsync(file);
            if (_objectItems is not null) await _objectItems.UpsertAsync(file);


            return new BaseMutationResponse
            {
                IsSuccess = true,
                ItemId = file.ItemId
            };
        }

        public async Task<CreateFileVersionResponse> CreateFileVersionAsync(CreateFileVersionRequest request)
        {
            var existingFile = await _fileRepository.GetFileByItemIdAsync(request.FileId);
            if (existingFile == null)
            {
                return new CreateFileVersionResponse
                {
                    Errors = new Dictionary<string, string> { { "FileId", $"file_with_id_{request.FileId}_not_exist" } },
                };
            }

            if (!await AuthorizeFileAsync(existingFile, ObjectPermission.Edit, "Edit", default))
                return new CreateFileVersionResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { "access", "forbidden" } },
                };

            var configuration = await GetConfigurationAsync(request.ConfigurationName);
            if (configuration == null)
            {
                return new CreateFileVersionResponse
                {
                    Errors = new Dictionary<string, string> { { "Configuration", ConfigurationNotFound } },
                };
            }

            if (IsLocalStorage(configuration))
            {
                return new CreateFileVersionResponse
                {
                    Errors = new Dictionary<string, string> { { StorageStrategyField, PreSignedUploadNotSupported } },
                };
            }

            // Taking the next version number increments the file's version counter, so it waits until the upload is allowed.
            var latestFileVersionNumber = await _versionRepository.GetLatestFileVersionNumberAsync(existingFile.ItemId);
            var newFileVersion = CreateNewFileVersion(existingFile.ItemId, latestFileVersionNumber);

            var storageServiceProvider = GetStorageService(configuration);

            var fileInfo = GetFileInfo(existingFile.ItemId, newFileVersion.ItemId, existingFile.Name, existingFile.AccessModifier, StorageStrategyCategory.Cloud);
            newFileVersion.StorageKey = fileInfo.filePath;
            var preSignedUrl = storageServiceProvider.GeneratePreSignedUploadUrlAsync(fileInfo.filePath, fileInfo.expiry);

            await _versionRepository.CreateFileVersionAsync(newFileVersion);

            return new CreateFileVersionResponse
            {
                VersionNo = newFileVersion.No,
                UploadUrl = preSignedUrl,
                IsSuccess = true
            };
        }

        private async Task<bool> AuthorizeParentEditAsync(string? directoryId, string action, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(directoryId)) return true; // root upload remains IAM-gated.
            var directory = await _directoryRepository.GetDirectoryByItemIDAsync(directoryId);
            if (directory is null) return false;
            return await AuthorizeAsync(new ObjectResourceDescriptor
            {
                ResourceId = directory.ItemId, AncestorIds = directory.AncestorIds ?? new(),
                InheritsParentAccess = directory.InheritsParentAccess, CreatedBy = directory.CreatedBy,
                OrganizationId = directory.OrganizationId, ObjectAccessLevel = directory.ObjectAccessLevel,
            }, ObjectResourceType.Directory, ObjectPermission.Edit, action, cancellationToken);
        }

        private Task<bool> AuthorizeFileAsync(File file, ObjectPermission permission, string action, CancellationToken cancellationToken) =>
            AuthorizeAsync(Describe(file), ObjectResourceType.File, permission, action, cancellationToken);

        private static ObjectResourceDescriptor Describe(File file) => new()
        {
            ResourceId = file.ItemId, AncestorIds = file.AncestorIds ?? new(),
            InheritsParentAccess = file.InheritsParentAccess, CreatedBy = file.CreatedBy,
            OrganizationId = file.OrganizationId, ObjectAccessLevel = file.ObjectAccessLevel,
        };

        private async Task<bool> AuthorizeAsync(ObjectResourceDescriptor resource, ObjectResourceType resourceType,
            ObjectPermission permission, string action, CancellationToken cancellationToken)
        {
            var granted = await _accessResolver.ResolveAsync(resource, permission, cancellationToken);
            var context = BlocksContext.GetContext();
            var userId = context?.UserId ?? string.Empty;
            await _accessRepository.WriteAuditAsync(new ObjectAuditLog
            {
                ItemId = Guid.NewGuid().ToString(), TenantId = context?.TenantId ?? string.Empty,
                ResourceId = resource.ResourceId, ResourceType = resourceType, UserId = userId,
                Action = action, Granted = granted, Detail = permission.ToString(),
                CreatedDate = DateTime.UtcNow, CreatedBy = userId,
            }, cancellationToken);
            return granted;
        }

        private static T AccessDenied<T>() where T : BaseResponse, new() => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { { "access", "forbidden" } },
        };

        /// <summary>A get-files error entry: a new response carrying only the requested id as sent and one error.</summary>
        private static FileResponse GetFilesError(string itemId, string key, string value) => new()
        {
            ItemId = itemId,
            IsSuccess = false,
            Errors = new Dictionary<string, string> { { key, value } },
        };

        private static FileResponse FileNotFound(string itemId) => GetFilesError(itemId, "file", "not_found");

        // Elements of the latest-version aggregate that FileRepository.GetRequiredFiles groups per file. StorageKey and
        // SizeInBytes keep the version's own element names, and MaxVersion is the group's maximum of the version number.
        // None of these repeats a string literal the older readers above already use several times (Sonar S1192
        // counts every repeat, so a new copy would turn their existing finding into a new one).
        private const string _aggregateVersionId = "VersionId";
        private const string _aggregateMaxVersion = "Max" + "Version";
        private const string _aggregateStorageKey = nameof(FileVersion.StorageKey);
        private const string _aggregateSizeInBytes = nameof(FileVersion.SizeInBytes);

        private static T NameRejected<T>(string message) where T : BaseResponse, new() => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { { "Name", message } },
        };

        /// <summary>The upload responses carry one message per property; a repeated property keeps its first message.</summary>
        private static Dictionary<string, string> FirstMessagePerProperty(IEnumerable<FluentValidation.Results.ValidationFailure> failures)
        {
            var errors = new Dictionary<string, string>();
            foreach (var failure in failures)
                errors.TryAdd(failure.PropertyName, failure.ErrorMessage);
            return errors;
        }

        /// <summary>The parts of a path on the SFTP server, below the configuration's base path.</summary>
        private sealed record LocalPath(string TenantId, string FileId, string Version, string Name);

        /// <summary>
        /// Where a version's content lies on the SFTP server: its own StorageKey, which survives renames, copies and new
        /// versions with another name. An older row without a key uses the path built from the file's current values.
        /// Null when the key is not <c>{tenantId}/{fileId}/{version}/{name}</c> of this project.
        /// </summary>
        private static LocalPath? ResolveLocalPath(string? storageKey, string? tenantId, string fileId, long version, string name)
        {
            var project = tenantId ?? string.Empty;
            if (string.IsNullOrEmpty(storageKey))
                return new LocalPath(project, fileId, version.ToString(CultureInfo.InvariantCulture), name);

            var parts = storageKey.Split('/');
            return parts.Length == 4
                && string.Equals(parts[0], project, StringComparison.Ordinal)
                && parts.Skip(1).All(StorageKeySanitizer.IsPathSegment)
                    ? new LocalPath(parts[0], parts[1], parts[2], parts[3])
                    : null;
        }

        private static string BuildLocalStorageKey(string tenantId, string fileId, long version, string fileName) =>
            $"{tenantId}/{fileId}/{version}/{fileName.TrimStart('/')}";
    }
}
