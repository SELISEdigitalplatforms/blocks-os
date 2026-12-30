using Blocks.Genesis;
using DomainService.Storage;
using MongoDB.Driver;
using Storage.DomainService.Entities;
using Storage.DomainService.Enums;
using Blocks.Genesis.Entities.Data;
using FileDirectory = Blocks.Genesis.Entities.Data.FileDirectory;
using File = Blocks.Genesis.Entities.Data.File;

namespace Storage.DomainService.Services
{
    /// <summary>
    /// Finding objects: search by name, and the trash.
    /// </summary>
    /// <remarks>
    /// Split out from <c>ObjectManagementService</c>, which the specification groups this
    /// with, for the same reason the listing and hierarchy services were split: that class
    /// is about who may do what, and these are reads over the object collections. The
    /// behaviour is the specified behaviour; only the file boundary differs.
    ///
    /// Search is a case-insensitive substring match, and the user's text is escaped before
    /// it reaches the regex so a query containing regex metacharacters is matched
    /// literally rather than running as a pattern. Full-text search is Phase 2.
    ///
    /// Both reads filter through the access resolver, so a match the caller may not view
    /// never reaches them. Pages are assembled after filtering, so reading goes on until the
    /// page is full or nothing is left, up to a fixed number of reads. After the last allowed
    /// read a page can come back shorter than the limit, or empty, while more results remain;
    /// callers follow <c>NextCursor</c> rather than assuming a full page means more. Whenever
    /// <c>HasMore</c> is set there is a cursor.
    /// </remarks>
    public class ObjectDiscoveryService : IObjectDiscoveryService
    {
        private const string RestoreAuditAction = "Restore";
        private const string DeleteAuditAction = "Delete";
        private const string ObjectItemCollection = "ObjectItems";
        private const int MaxLimit = 200;

        // Bounds the work done for a page whose rows are mostly filtered out, as in ObjectListingService.
        private const int MaxRoundsPerPage = 20;

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IObjectAccessResolver _resolver;
        private readonly IObjectAccessRepository _accessRepository;
        private readonly IFileManagementService _fileManagementService;
        private readonly IFileDirectoryManagementService _fileDirectoryManagementService;
        private readonly IObjectItemRepository? _objectItems;
        private readonly IObjectItemWriter? _objectItemWriter;

        public ObjectDiscoveryService(
            IDbContextProvider dbContextProvider,
            IObjectAccessResolver resolver,
            IObjectAccessRepository accessRepository,
            IFileManagementService fileManagementService,
            IFileDirectoryManagementService fileDirectoryManagementService,
            IObjectItemRepository? objectItems = null,
            IObjectItemWriter? objectItemWriter = null)
        {
            _dbContextProvider = dbContextProvider;
            _resolver = resolver;
            _accessRepository = accessRepository;
            _fileManagementService = fileManagementService;
            _fileDirectoryManagementService = fileDirectoryManagementService;
            _objectItems = objectItems;
            _objectItemWriter = objectItemWriter;
        }

        private static string TenantId => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string UserId => BlocksContext.GetContext()?.UserId ?? string.Empty;

        private IMongoCollection<FileDirectory> Directories => _dbContextProvider.GetCollection<FileDirectory>("FileDirectories");
        private IMongoCollection<File> Files => _dbContextProvider.GetCollection<File>("Files");

        public Task<VisibleChildrenPage> SearchAsync(
            string query,
            string? directoryId = null,
            StructureType? type = null,
            string? cursor = null,
            int limit = 50,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return Task.FromResult(new VisibleChildrenPage());
            }

            var blocksContext = BlocksContext.GetContext();
            var organizationId = blocksContext?.Impersonated == false ? blocksContext?.OrganizationId : string.Empty;
            return AssembleObjectItemPageAsync(null, false, directoryId, organizationId, type, query, false, cursor, limit, cancellationToken);
        }

        public Task<VisibleChildrenPage> GetObjectAsync(
            string? parentDirectoryId, StructureType? type = null, string? search = null,
            string? cursor = null, int limit = 50, CancellationToken cancellationToken = default)
        {
            var blocksContext = BlocksContext.GetContext();
            var organizationId = blocksContext?.Impersonated == false ? blocksContext?.OrganizationId : string.Empty;

            return AssembleObjectItemPageAsync(parentDirectoryId, true, null, organizationId, type, search, false, cursor, limit, cancellationToken);
        }

        public Task<VisibleChildrenPage> GetTrashAsync(
            StructureType? type = null, string? cursor = null, int limit = 50,
            CancellationToken cancellationToken = default)
        {
            var blocksContext = BlocksContext.GetContext();
            var organizationId = blocksContext?.Impersonated == false ? blocksContext?.OrganizationId : string.Empty;
            return AssembleObjectItemPageAsync(null, false, null, organizationId, type, null, true, cursor, limit, cancellationToken);
        }

        public Task<VisibleChildrenPage> GetSharedAsync(
            StructureType? type = null, string? cursor = null, int limit = 50,
            CancellationToken cancellationToken = default)
        {
            return AssembleObjectItemPageAsync(null, false, null, null, type, null, false, cursor, limit, cancellationToken, sharedOnly: true);
        }

        private async Task<VisibleChildrenPage> AssembleObjectItemPageAsync(
            string? parentDirectoryId, bool filterByParent, string? directoryId, string? organizationId, StructureType? type, string? search, bool archived,
            string? cursor, int limit, CancellationToken cancellationToken, bool sharedOnly = false)
        {
            if (_objectItems is null)
            {
                throw new InvalidOperationException("ObjectItem repository is required for object discovery.");
            }

            limit = Math.Clamp(limit, 1, MaxLimit);
            if (!string.IsNullOrWhiteSpace(parentDirectoryId))
            {
                var parent = await Directories.Find(Builders<FileDirectory>.Filter.Eq(d => d.ItemId, parentDirectoryId)
                    & Builders<FileDirectory>.Filter.Eq(d => d.IsArchived, false)).FirstOrDefaultAsync(cancellationToken);
                if (parent is null || !await _resolver.ResolveAsync(Describe(parent), ObjectPermission.View, cancellationToken))
                    return new VisibleChildrenPage();
            }

            var position = await RestorePositionAsync(ObjectCursor.Decode(cursor), cancellationToken);
            var visible = new List<VisibleChildItem>();
            var exhausted = false;

            for (var round = 0; round < MaxRoundsPerPage && visible.Count <= limit && !exhausted; round++)
            {
                // One extra row tells whether anything follows this page without a second query. When the
                // first read did not fill the page, most rows are filtered out, so the next ones read more.
                var take = (round == 0 ? limit : MaxLimit) + 1;
                var rows = await _objectItems.FindPageAsync(new ObjectItemQuery
                {
                    ParentDirectoryId = parentDirectoryId,
                    FilterByParent = filterByParent,
                    DirectoryId = directoryId,
                    Type = type,
                    Search = search,
                    IsArchived = archived,
                    Cursor = position,
                    Take = take,
                    OrganizationId = organizationId
                }, cancellationToken);

                exhausted = rows.Count < take;
                if (rows.Count == 0) break;
                position = new ObjectCursor { Type = rows[^1].Type, Name = rows[^1].Name, ItemId = rows[^1].ObjectReferenceId };

                await AddVisibleAsync(visible, rows, limit, sharedOnly, cancellationToken);
            }

            string? nextCursor = null;
            if (visible.Count > limit)
            {
                visible.RemoveAt(visible.Count - 1);
                var last = visible[^1];
                nextCursor = new ObjectCursor { Type = last.Type, Name = last.Name, ItemId = last.ItemId }.Encode();
            }
            else if (!exhausted)
            {
                // The next page starts after the last row read. The caller may not be allowed to see that row,
                // so its name stays out of the cursor; RestorePositionAsync looks it up again.
                nextCursor = new ObjectCursor { Type = position!.Type, ItemId = position.ItemId }.Encode();
            }

            return new VisibleChildrenPage
            {
                Items = visible,
                HasMore = nextCursor is not null,
                NextCursor = nextCursor,
                TotalChildCount = visible.Count,
            };
        }

        /// <summary>Adds the rows the caller may view, up to one more than the page holds.</summary>
        private async Task AddVisibleAsync(
            List<VisibleChildItem> visible, List<ObjectItem> rows, int limit, bool sharedOnly, CancellationToken cancellationToken)
        {
            var descriptors = rows.ToDictionary(i => i.ObjectReferenceId, Describe, StringComparer.Ordinal);
            var candidates = descriptors.Values.ToList();
            if (sharedOnly)
            {
                var sharedIds = await GetMatchingShareResourceIdsAsync(candidates, cancellationToken);
                candidates = candidates
                    .Where(d => !string.Equals(d.CreatedBy, UserId, StringComparison.Ordinal) && HasMatchingShare(d, sharedIds))
                    .ToList();
            }

            var permitted = await _resolver.FilterPermittedAsync(candidates, ObjectPermission.View, cancellationToken);
            var permittedIds = permitted.Select(d => d.ResourceId).ToHashSet(StringComparer.Ordinal);
            foreach (var row in rows.Where(r => permittedIds.Contains(r.ObjectReferenceId)))
            {
                var flags = await _resolver.ResolveFlagsAsync(descriptors[row.ObjectReferenceId], cancellationToken);
                if (!flags.CanView) continue;
                visible.Add(ToVisibleItem(row, flags));
                if (visible.Count > limit) break;
            }
        }

        /// <summary>Puts back the name of the row a cursor without a name points at.</summary>
        private async Task<ObjectCursor?> RestorePositionAsync(ObjectCursor? cursor, CancellationToken cancellationToken)
        {
            if (cursor is null || cursor.Name.Length > 0) return cursor;

            var row = await _dbContextProvider.GetCollection<ObjectItem>(ObjectItemCollection)
                .Find(Builders<ObjectItem>.Filter.Eq(i => i.ObjectReferenceId, cursor.ItemId))
                .FirstOrDefaultAsync(cancellationToken);
            return row is null ? cursor : new ObjectCursor { Type = cursor.Type, Name = row.Name, ItemId = cursor.ItemId };
        }

        private static ObjectResourceDescriptor Describe(ObjectItem item) => new()
        {
            ResourceId = item.ObjectReferenceId,
            AncestorIds = item.AncestorIds ?? new List<string>(),
            InheritsParentAccess = item.InheritsParentAccess,
            CreatedBy = item.CreatedBy,
            OrganizationId = item.OrganizationId,
            ObjectAccessLevel = item.ObjectAccessLevel,
        };

        private static VisibleChildItem ToVisibleItem(ObjectItem item, ObjectPermissionFlags flags) => new()
        {
            ItemId = item.ObjectReferenceId,
            Name = item.Name,
            Type = item.Type,
            ParentDirectoryId = item.ParentDirectoryId,
            SizeInBytes = item.SizeInBytes,
            Extension = item.Extension,
            ContentType = item.ContentType,
            CreatedDate = item.CreatedDate,
            LastUpdatedDate = item.LastUpdatedDate,
            CreatedBy = item.CreatedBy,
            IsDefault = item.IsDefault,
            Permissions = flags,
        };

        public async Task<TrashOperationResult> RestoreAsync(string resourceId, CancellationToken cancellationToken = default)
        {
            var directory = await FindArchivedDirectoryAsync(resourceId, cancellationToken);
            if (directory is not null)
            {
                // The caller's right to the directory itself comes first: a refused restore must change nothing.
                if (await _resolver.ResolveAsync(Describe(directory), ObjectPermission.Delete, cancellationToken)
                    && !await RestoreArchivedAncestorsAsync(resourceId, ObjectResourceType.Directory, directory.AncestorIds, cancellationToken))
                {
                    return TrashOperationResult.Failure(TrashOperationStatus.NotPermitted);
                }

                var restore = await _fileDirectoryManagementService.RestoreDirectoryAsync(resourceId, cancellationToken);
                return restore.Status switch
                {
                    DirectoryOperationStatus.Succeeded => TrashOperationResult.Success(),
                    DirectoryOperationStatus.NotPermitted => TrashOperationResult.Failure(TrashOperationStatus.NotPermitted),
                    _ => TrashOperationResult.Failure(TrashOperationStatus.NotFound),
                };
            }

            var file = await FindArchivedFileAsync(resourceId, cancellationToken);
            if (file is null)
            {
                return TrashOperationResult.Failure(TrashOperationStatus.NotFound);
            }

            if (!await _resolver.ResolveAsync(Describe(file), ObjectPermission.Delete, cancellationToken))
            {
                await AuditAsync(resourceId, ObjectResourceType.File, RestoreAuditAction, false, null, cancellationToken);
                return TrashOperationResult.Failure(TrashOperationStatus.NotPermitted);
            }

            // As the directory delete finds files: by the ancestor list or by the directory id, which older files may have alone.
            List<string> above = [.. file.AncestorIds ?? [], .. string.IsNullOrEmpty(file.DirectoryId) ? Array.Empty<string>() : [file.DirectoryId]];
            if (!await RestoreArchivedAncestorsAsync(resourceId, ObjectResourceType.File, above, cancellationToken))
            {
                return TrashOperationResult.Failure(TrashOperationStatus.NotPermitted);
            }

            file.IsArchived = false;
            file.LastUpdatedBy = UserId;
            file.LastUpdatedDate = DateTime.UtcNow;

            await Files.UpdateOneAsync(
                Builders<File>.Filter.Eq(f => f.ItemId, resourceId),
                Builders<File>.Update
                    .Set(f => f.IsArchived, file.IsArchived)
                    .Set(f => f.LastUpdatedBy, file.LastUpdatedBy)
                    .Set(f => f.LastUpdatedDate, file.LastUpdatedDate),
                cancellationToken: cancellationToken);
            if (_objectItemWriter is not null) await _objectItemWriter.UpsertAsync(file, cancellationToken);

            await AuditAsync(resourceId, ObjectResourceType.File, RestoreAuditAction, true, null, cancellationToken);
            return TrashOperationResult.Success();
        }

        /// <summary>
        /// Takes the directories above a restored item out of the trash too. Otherwise the item would be in no listing at
        /// all, and deleting its directory from the trash would delete the restored item with it. Only the directories
        /// themselves come back; whatever else is in them stays in the trash. False = the caller may not restore one of
        /// them, and nothing was changed.
        /// </summary>
        private async Task<bool> RestoreArchivedAncestorsAsync(
            string resourceId, ObjectResourceType resourceType, List<string>? ancestorIds, CancellationToken cancellationToken)
        {
            if (ancestorIds is not { Count: > 0 }) return true;

            var archived = await (await Directories.FindAsync(
                    Builders<FileDirectory>.Filter.In(d => d.ItemId, ancestorIds)
                    & Builders<FileDirectory>.Filter.Eq(d => d.IsArchived, true),
                    cancellationToken: cancellationToken))
                .ToListAsync(cancellationToken);
            if (archived.Count == 0) return true;

            foreach (var ancestor in archived)
            {
                if (await _resolver.ResolveAsync(Describe(ancestor), ObjectPermission.Delete, cancellationToken)) continue;
                await AuditAsync(resourceId, resourceType, RestoreAuditAction, false, "its directory is in the trash", cancellationToken);
                return false;
            }

            foreach (var ancestor in archived)
            {
                ancestor.IsArchived = false;
                ancestor.LastUpdatedBy = UserId;
                ancestor.LastUpdatedDate = DateTime.UtcNow;
                await Directories.UpdateOneAsync(
                    Builders<FileDirectory>.Filter.Eq(d => d.ItemId, ancestor.ItemId),
                    Builders<FileDirectory>.Update
                        .Set(d => d.IsArchived, false)
                        .Set(d => d.LastUpdatedBy, ancestor.LastUpdatedBy)
                        .Set(d => d.LastUpdatedDate, ancestor.LastUpdatedDate),
                    cancellationToken: cancellationToken);
                if (_objectItemWriter is not null) await _objectItemWriter.UpsertAsync(ancestor, cancellationToken);
                await AuditAsync(ancestor.ItemId, ObjectResourceType.Directory, RestoreAuditAction, true, "with an item in it", cancellationToken);
            }

            return true;
        }

        public async Task<TrashOperationResult> DeleteFromTrashAsync(string resourceId, CancellationToken cancellationToken = default)
        {
            var directory = await FindArchivedDirectoryAsync(resourceId, cancellationToken);
            if (directory is not null)
            {
                var directoryDeletion = await _fileDirectoryManagementService.DeleteDirectoryAsync(
                    resourceId, permanent: true, cancellationToken: cancellationToken);
                return directoryDeletion.Status switch
                {
                    DirectoryOperationStatus.Succeeded => TrashOperationResult.Success(),
                    DirectoryOperationStatus.StorageDeleteFailed => TrashOperationResult.Failure(TrashOperationStatus.StorageDeleteFailed),
                    DirectoryOperationStatus.NotPermitted => TrashOperationResult.Failure(TrashOperationStatus.NotPermitted),
                    _ => TrashOperationResult.Failure(TrashOperationStatus.NotFound),
                };
            }

            var file = await FindArchivedFileAsync(resourceId, cancellationToken);
            if (file is null)
            {
                return TrashOperationResult.Failure(TrashOperationStatus.NotFound);
            }

            if (!await _resolver.ResolveAsync(Describe(file), ObjectPermission.Delete, cancellationToken))
            {
                await AuditAsync(resourceId, ObjectResourceType.File, DeleteAuditAction, false, "permanent refused", cancellationToken);
                return TrashOperationResult.Failure(TrashOperationStatus.NotPermitted);
            }

            var deletion = await _fileManagementService.DeleteFileAsync(new DeleteFileRequest
            {
                FileId = file.ItemId,
                ConfigurationName = file.ConfigurationName,
                Permanent = true,
            });
            if (FileManagementService.IsStorageDeleteFailure(deletion))
            {
                await AuditAsync(resourceId, ObjectResourceType.File, DeleteAuditAction, false, "storage delete failed", cancellationToken);
                return TrashOperationResult.Failure(TrashOperationStatus.StorageDeleteFailed);
            }
            if (!deletion.IsSuccess)
            {
                return TrashOperationResult.Failure(TrashOperationStatus.NotFound);
            }

            await AuditAsync(resourceId, ObjectResourceType.File, DeleteAuditAction, true, "permanent", cancellationToken);
            return TrashOperationResult.Success();
        }

        private async Task<HashSet<string>> GetMatchingShareResourceIdsAsync(
            IEnumerable<ObjectResourceDescriptor> descriptors, CancellationToken cancellationToken)
        {
            var descriptorList = descriptors.ToList();
            var resourceIds = descriptorList
                .SelectMany(RelevantResourceIds)
                .Distinct(StringComparer.Ordinal);
            var policies = await _accessRepository.GetByResourcesAsync(resourceIds, cancellationToken);
            var context = BlocksContext.GetContext();

            return policies
                .Where(p => p.Effect == ObjectEffect.Allow)
                .Where(p => p.Permission >= ObjectPermission.View)
                .Where(p => MatchesSharePrincipal(p, context))
                .Select(p => p.ResourceId)
                .ToHashSet(StringComparer.Ordinal);
        }

        private static bool HasMatchingShare(
            ObjectResourceDescriptor descriptor, IReadOnlySet<string> sharedPolicyResourceIds) =>
            RelevantResourceIds(descriptor).Any(sharedPolicyResourceIds.Contains);

        private static IEnumerable<string> RelevantResourceIds(ObjectResourceDescriptor descriptor)
        {
            yield return descriptor.ResourceId;

            if (!descriptor.InheritsParentAccess) yield break;

            for (var i = descriptor.AncestorIds.Count - 1; i >= 0; i--)
            {
                yield return descriptor.AncestorIds[i];
            }
        }

        private static bool MatchesSharePrincipal(ObjectAccessPolicy policy, BlocksContext? context) => policy.PrincipalType switch
        {
            // "Everyone" grants every tenant user View+ access unconditionally - see
            // ObjectAccessResolver's own principal switch, which already treats it this way. This
            // case was missing here, so a resource shared with "Everyone" fell through to `_ =>
            // false` and never appeared in anyone's "shared with me" listing, even though the same
            // resource resolved as fully viewable through the direct-access path.
            ObjectPrincipalType.Everyone => true,
            ObjectPrincipalType.User => !string.IsNullOrEmpty(policy.PrincipalId)
                                        && string.Equals(policy.PrincipalId, context?.UserId, StringComparison.Ordinal),
            ObjectPrincipalType.Role => !string.IsNullOrEmpty(policy.PrincipalId)
                                        && context?.Roles is not null
                                        && context.Roles.Contains(policy.PrincipalId, StringComparer.Ordinal)
                                        && (!HasOrganizationScope(policy)
                                            || string.Equals(policy.OrganizationId, context.OrganizationId, StringComparison.Ordinal)),
            ObjectPrincipalType.Organization => !string.IsNullOrEmpty(policy.PrincipalId)
                                                && !string.IsNullOrEmpty(context?.OrganizationId)
                                                && string.Equals(policy.PrincipalId, context.OrganizationId, StringComparison.Ordinal),
            _ => false,
        };

        private static bool HasOrganizationScope(ObjectAccessPolicy policy) =>
            policy.PrincipalType == ObjectPrincipalType.Role
            && !string.IsNullOrWhiteSpace(policy.OrganizationId)
            && !string.Equals(policy.OrganizationId, "default", StringComparison.OrdinalIgnoreCase);

        private async Task<FileDirectory?> FindArchivedDirectoryAsync(string resourceId, CancellationToken cancellationToken) =>
            await (await Directories.FindAsync(
                    Builders<FileDirectory>.Filter.And(
                        Builders<FileDirectory>.Filter.Eq(d => d.ItemId, resourceId),
                        Builders<FileDirectory>.Filter.Eq(d => d.IsArchived, true)),
                    cancellationToken: cancellationToken))
                .FirstOrDefaultAsync(cancellationToken);

        private async Task<File?> FindArchivedFileAsync(string resourceId, CancellationToken cancellationToken) =>
            await (await Files.FindAsync(
                    Builders<File>.Filter.And(
                        Builders<File>.Filter.Eq(f => f.ItemId, resourceId),
                        Builders<File>.Filter.Eq(f => f.IsArchived, true)),
                    cancellationToken: cancellationToken))
                .FirstOrDefaultAsync(cancellationToken);

        private static ObjectResourceDescriptor Describe(FileDirectory directory) => new()
        {
            ResourceId = directory.ItemId,
            AncestorIds = directory.AncestorIds ?? new List<string>(),
            InheritsParentAccess = directory.InheritsParentAccess,
            CreatedBy = directory.CreatedBy,
            OrganizationId = directory.OrganizationId,
            ObjectAccessLevel = directory.ObjectAccessLevel,
        };

        private static ObjectResourceDescriptor Describe(File file) => new()
        {
            ResourceId = file.ItemId,
            AncestorIds = file.AncestorIds ?? new List<string>(),
            InheritsParentAccess = file.InheritsParentAccess,
            CreatedBy = file.CreatedBy,
            OrganizationId = file.OrganizationId,
            ObjectAccessLevel = file.ObjectAccessLevel,
        };

        private Task AuditAsync(
            string resourceId, ObjectResourceType resourceType, string action, bool granted,
            string? detail, CancellationToken cancellationToken) =>
            _accessRepository.WriteAuditAsync(new ObjectAuditLog
            {
                ItemId = Guid.NewGuid().ToString(),
                TenantId = TenantId,
                ResourceId = resourceId,
                ResourceType = resourceType,
                UserId = UserId,
                Action = action,
                Granted = granted,
                Detail = detail,
                CreatedDate = DateTime.UtcNow,
            }, cancellationToken);
    }
}
