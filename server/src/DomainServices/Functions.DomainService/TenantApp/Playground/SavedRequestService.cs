namespace Functions.DomainService.TenantApp.Playground
{
    /// <summary>The team's saved Playground requests: rules for create, change, delete (version checked) and limits.</summary>
    public interface ISavedRequestService
    {
        Task<SavedItems> ListAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<Folder> CreateFolderAsync(string tenantId, string userId, string? name, CancellationToken cancellationToken = default);
        Task<Folder> RenameFolderAsync(string tenantId, string userId, string folderId, string? name, int expectedVersion, CancellationToken cancellationToken = default);
        Task DeleteFolderAsync(string tenantId, string folderId, int expectedVersion, CancellationToken cancellationToken = default);
        Task<SavedRequest> CreateRequestAsync(string tenantId, string userId, SavedRequestInput input, CancellationToken cancellationToken = default);
        Task<SavedRequest> UpdateRequestAsync(string tenantId, string userId, string requestId, SavedRequestUpdate input, CancellationToken cancellationToken = default);
        Task DeleteRequestAsync(string tenantId, string requestId, int expectedVersion, CancellationToken cancellationToken = default);
        Task<SavedRequest> AddExampleAsync(string tenantId, string userId, string requestId, SavedExample? example, int expectedVersion, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ISavedRequestService"/>
    public sealed class SavedRequestService(ISavedRequestRepository repository, TimeProvider? clock = null) : ISavedRequestService
    {
        private const string FolderMissing = "The folder was not found.";
        private const string RequestMissing = "The saved request was not found.";
        private const string Moved = "Someone changed this before you; reload and try again.";

        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        public async Task<SavedItems> ListAsync(string tenantId, CancellationToken cancellationToken = default)
            => new(await repository.ListFoldersAsync(tenantId, cancellationToken), await repository.ListRequestsAsync(tenantId, cancellationToken));

        public async Task<Folder> CreateFolderAsync(string tenantId, string userId, string? name, CancellationToken cancellationToken = default)
        {
            var clean = PlaygroundRules.CleanName(name);
            if (await repository.CountFoldersAsync(tenantId, cancellationToken) >= PlaygroundLimits.MaxFolders)
                throw FunctionAppException.Conflict($"Folder limit reached ({PlaygroundLimits.MaxFolders} per project).");
            var now = Now();
            var folder = new Folder
            {
                Id = NewId(), TenantId = tenantId, Name = clean, Version = 1,
                CreatedBy = userId, CreatedAt = now, UpdatedBy = userId, UpdatedAt = now,
            };
            await repository.InsertFolderAsync(folder, cancellationToken);
            return folder;
        }

        public async Task<Folder> RenameFolderAsync(string tenantId, string userId, string folderId, string? name, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var clean = PlaygroundRules.CleanName(name);
            var folder = await repository.GetFolderAsync(tenantId, folderId, cancellationToken) ?? throw FunctionAppException.NotFound(FolderMissing);
            if (folder.Version != expectedVersion) throw FunctionAppException.Conflict(Moved);
            folder.Name = clean;
            folder.Version = expectedVersion + 1;
            folder.UpdatedBy = userId;
            folder.UpdatedAt = Now();
            if (!await repository.ReplaceFolderAsync(folder, expectedVersion, cancellationToken)) throw FunctionAppException.Conflict(Moved);
            return folder;
        }

        public async Task DeleteFolderAsync(string tenantId, string folderId, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var folder = await repository.GetFolderAsync(tenantId, folderId, cancellationToken) ?? throw FunctionAppException.NotFound(FolderMissing);
            if (folder.Version != expectedVersion) throw FunctionAppException.Conflict(Moved);
            if (!await repository.DeleteFolderAsync(tenantId, folderId, expectedVersion, cancellationToken)) throw FunctionAppException.Conflict(Moved);
        }

        public async Task<SavedRequest> CreateRequestAsync(string tenantId, string userId, SavedRequestInput input, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(input);
            PlaygroundRules.Clean(input);
            await RequireFolderAsync(tenantId, input.FolderId, cancellationToken);
            if (await repository.CountRequestsAsync(tenantId, cancellationToken) >= PlaygroundLimits.MaxRequests)
                throw FunctionAppException.Conflict($"Request limit reached ({PlaygroundLimits.MaxRequests} per project).");
            var now = Now();
            var request = new SavedRequest { Id = NewId(), TenantId = tenantId, Version = 1, CreatedBy = userId, CreatedAt = now, UpdatedBy = userId, UpdatedAt = now };
            Copy(input, request);
            await repository.InsertRequestAsync(request, cancellationToken);
            return request;
        }

        public async Task<SavedRequest> UpdateRequestAsync(string tenantId, string userId, string requestId, SavedRequestUpdate input, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(input);
            PlaygroundRules.Clean(input);
            var request = await GetCurrentAsync(tenantId, requestId, input.ExpectedVersion, cancellationToken);
            await RequireFolderAsync(tenantId, input.FolderId, cancellationToken);
            Copy(input, request);
            return await SaveAsync(request, userId, input.ExpectedVersion, cancellationToken);
        }

        public async Task DeleteRequestAsync(string tenantId, string requestId, int expectedVersion, CancellationToken cancellationToken = default)
        {
            await GetCurrentAsync(tenantId, requestId, expectedVersion, cancellationToken);
            if (!await repository.DeleteRequestAsync(tenantId, requestId, expectedVersion, cancellationToken)) throw FunctionAppException.Conflict(Moved);
        }

        public async Task<SavedRequest> AddExampleAsync(string tenantId, string userId, string requestId, SavedExample? example, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var clean = PlaygroundRules.CleanExample(example, Now());
            var request = await GetCurrentAsync(tenantId, requestId, expectedVersion, cancellationToken);
            request.Examples = [clean, .. request.Examples.Take(PlaygroundLimits.MaxExamples - 1)];
            return await SaveAsync(request, userId, expectedVersion, cancellationToken);
        }

        private async Task<SavedRequest> GetCurrentAsync(string tenantId, string requestId, int expectedVersion, CancellationToken cancellationToken)
        {
            var request = await repository.GetRequestAsync(tenantId, requestId, cancellationToken) ?? throw FunctionAppException.NotFound(RequestMissing);
            if (request.Version != expectedVersion) throw FunctionAppException.Conflict(Moved);
            return request;
        }

        private async Task<SavedRequest> SaveAsync(SavedRequest request, string userId, int expectedVersion, CancellationToken cancellationToken)
        {
            request.Version = expectedVersion + 1;
            request.UpdatedBy = userId;
            request.UpdatedAt = Now();
            if (!await repository.ReplaceRequestAsync(request, expectedVersion, cancellationToken)) throw FunctionAppException.Conflict(Moved);
            return request;
        }

        private async Task RequireFolderAsync(string tenantId, string? folderId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(folderId)) return;
            if (await repository.GetFolderAsync(tenantId, folderId, cancellationToken) is null)
                throw FunctionAppException.BadRequest("The folder does not exist.");
        }

        private static void Copy(SavedRequestInput from, SavedRequest to)
        {
            to.Name = from.Name;
            to.FolderId = string.IsNullOrEmpty(from.FolderId) ? null : from.FolderId;
            to.Kind = from.Kind;
            to.FunctionId = from.FunctionId;
            to.Method = from.Method;
            to.Path = from.Path;
            to.Params = from.Params;
            to.Headers = from.Headers;
            to.BodyMode = from.BodyMode;
            to.Body = from.Body;
            to.FormFields = from.FormFields;
            to.AuthMode = from.AuthMode;
            to.ActionName = from.ActionName;
            to.ScheduleIndex = from.ScheduleIndex;
            to.Tests = from.Tests;
            to.Settings = from.Settings;
        }

        private DateTime Now() => _clock.GetUtcNow().UtcDateTime;

        private static string NewId() => Guid.NewGuid().ToString("N");
    }
}
