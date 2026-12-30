using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Playground;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>In-memory saved requests (the real repository is Mongo only).</summary>
    internal sealed class FakeSavedRequestRepository : ISavedRequestRepository
    {
        public List<Folder> Folders { get; } = [];
        public List<SavedRequest> Requests { get; } = [];

        public Task<IReadOnlyList<Folder>> ListFoldersAsync(string tenantId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Folder>>([.. Folders.Where(f => f.TenantId == tenantId)]);
        public Task<IReadOnlyList<SavedRequest>> ListRequestsAsync(string tenantId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<SavedRequest>>([.. Requests.Where(r => r.TenantId == tenantId)]);
        public Task<long> CountFoldersAsync(string tenantId, CancellationToken cancellationToken = default) => Task.FromResult((long)Folders.Count(f => f.TenantId == tenantId));
        public Task<long> CountRequestsAsync(string tenantId, CancellationToken cancellationToken = default) => Task.FromResult((long)Requests.Count(r => r.TenantId == tenantId));
        public Task<Folder?> GetFolderAsync(string tenantId, string folderId, CancellationToken cancellationToken = default)
            => Task.FromResult(Folders.FirstOrDefault(f => f.TenantId == tenantId && f.Id == folderId));
        public Task<SavedRequest?> GetRequestAsync(string tenantId, string requestId, CancellationToken cancellationToken = default)
            => Task.FromResult(Requests.FirstOrDefault(r => r.TenantId == tenantId && r.Id == requestId));
        public Task InsertFolderAsync(Folder folder, CancellationToken cancellationToken = default) { Folders.Add(folder); return Task.CompletedTask; }
        public Task InsertRequestAsync(SavedRequest request, CancellationToken cancellationToken = default) { Requests.Add(request); return Task.CompletedTask; }
        public Task<bool> ReplaceFolderAsync(Folder folder, int expectedVersion, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> ReplaceRequestAsync(SavedRequest request, int expectedVersion, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DeleteFolderAsync(string tenantId, string folderId, int expectedVersion, CancellationToken cancellationToken = default)
        {
            Folders.RemoveAll(f => f.Id == folderId);
            Requests.RemoveAll(r => r.FolderId == folderId);
            return Task.FromResult(true);
        }
        public Task<bool> DeleteRequestAsync(string tenantId, string requestId, int expectedVersion, CancellationToken cancellationToken = default)
        {
            Requests.RemoveAll(r => r.Id == requestId);
            return Task.FromResult(true);
        }
    }

    /// <summary>Playground: saved requests of the team (rules, limits, no secrets) and runs of one function through the inbox.</summary>
    public sealed class PlaygroundTests
    {
        private const string Tenant = "TENANTA";
        private const string User = "u1";
        private const string OrderCreated = "order.created";

        private readonly FakeSavedRequestRepository _repository = new();
        private readonly SavedRequestService _saved;

        public PlaygroundTests() => _saved = new SavedRequestService(_repository);

        private static SavedRequestInput Input(string name = "List orders") => new() { Name = name, Path = "/orders" };

        private static async Task<int> StatusOf(Func<Task> call)
        {
            var thrown = await call.Should().ThrowAsync<FunctionAppException>();
            return thrown.Which.StatusCode;
        }

        // ---------------------------------------------------------------- saved requests

        [Fact]
        public async Task Update_WithAnOldVersion_Answers409_AndRightVersionRaisesIt()
        {
            var created = await _saved.CreateRequestAsync(Tenant, User, Input());
            created.Version.Should().Be(1);

            var stale = new SavedRequestUpdate { Name = "x", Path = "/x", ExpectedVersion = 7 };
            (await StatusOf(() => _saved.UpdateRequestAsync(Tenant, User, created.Id, stale))).Should().Be(409);

            var fresh = new SavedRequestUpdate { Name = "Renamed", Path = "/x", ExpectedVersion = 1 };
            var updated = await _saved.UpdateRequestAsync(Tenant, "u2", created.Id, fresh);
            updated.Version.Should().Be(2);
            updated.UpdatedBy.Should().Be("u2");
            updated.CreatedBy.Should().Be(User);
        }

        [Fact]
        public async Task DeleteWithAnOldVersion_Answers409_AndAnotherTenantsRequestIsNotFound()
        {
            var created = await _saved.CreateRequestAsync(Tenant, User, Input());

            (await StatusOf(() => _saved.DeleteRequestAsync(Tenant, created.Id, 5))).Should().Be(409);
            (await StatusOf(() => _saved.DeleteRequestAsync("OTHER", created.Id, 1))).Should().Be(404);
            _repository.Requests.Should().HaveCount(1);

            await _saved.DeleteRequestAsync(Tenant, created.Id, 1);
            _repository.Requests.Should().BeEmpty();
        }

        [Theory]
        [InlineData("cookie")]
        [InlineData("none")]
        [InlineData("bearer")]
        public void AuthMode_KnownModes_AreKept(string mode)
        {
            var input = Input();
            input.AuthMode = mode;
            PlaygroundRules.Clean(input);
            input.AuthMode.Should().Be(mode);
        }

        [Fact]
        public void AuthMode_Unknown_Answers400()
        {
            var input = Input();
            input.AuthMode = "session";
            var thrown = FluentActions.Invoking(() => PlaygroundRules.Clean(input)).Should().Throw<FunctionAppException>();
            thrown.Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task RequestLimit_Answers409_AfterTheLimit()
        {
            for (var i = 0; i < PlaygroundLimits.MaxRequests; i++) _repository.Requests.Add(new SavedRequest { Id = "r" + i, TenantId = Tenant });

            (await StatusOf(() => _saved.CreateRequestAsync(Tenant, User, Input()))).Should().Be(409);
            // another project is not affected
            (await _saved.CreateRequestAsync("OTHER", User, Input())).Version.Should().Be(1);
        }

        [Fact]
        public async Task FolderLimit_Answers409_AfterTheLimit()
        {
            for (var i = 0; i < PlaygroundLimits.MaxFolders; i++) _repository.Folders.Add(new Folder { Id = "f" + i, TenantId = Tenant });

            (await StatusOf(() => _saved.CreateFolderAsync(Tenant, User, "One more"))).Should().Be(409);
        }

        [Fact]
        public async Task DeletingAFolder_DeletesItsRequests_AndNotOthers()
        {
            var folder = await _saved.CreateFolderAsync(Tenant, User, "Orders");
            var inside = Input("in");
            inside.FolderId = folder.Id;
            await _saved.CreateRequestAsync(Tenant, User, inside);
            await _saved.CreateRequestAsync(Tenant, User, Input("outside"));

            await _saved.DeleteFolderAsync(Tenant, folder.Id, folder.Version);

            _repository.Requests.Select(r => r.Name).Should().Equal("outside");
        }

        [Fact]
        public async Task RequestInAFolderThatDoesNotExist_Answers400()
        {
            var input = Input();
            input.FolderId = "missing";

            (await StatusOf(() => _saved.CreateRequestAsync(Tenant, User, input))).Should().Be(400);
        }

        [Fact]
        public async Task Save_DropsAuthHeadersAndBearerValues_Silently()
        {
            var input = Input();
            input.Headers =
            [
                new KeyValue { Name = "Authorization", Value = "abc" },
                new KeyValue { Name = "cookie", Value = "s=1" },
                new KeyValue { Name = "X-Blocks-Key", Value = "k" },
                new KeyValue { Name = "Proxy-Authorization", Value = "p" },
                new KeyValue { Name = "x-token", Value = "bearer abc" },
                new KeyValue { Name = "Accept", Value = "application/json" },
            ];
            input.Params = [new KeyValue { Name = "t", Value = "Bearer abc" }, new KeyValue { Name = "page", Value = "1" }];
            input.FormFields = [new KeyValue { Name = "f", Value = "BEARER abc" }];

            var saved = await _saved.CreateRequestAsync(Tenant, User, input);

            saved.Headers.Select(h => h.Name).Should().Equal("Accept");
            saved.Params.Select(p => p.Name).Should().Equal("page");
            saved.FormFields.Should().BeEmpty();
        }

        [Fact]
        public async Task TooLargeBody_Answers400()
        {
            var input = Input();
            input.Body = new string('a', PlaygroundLimits.MaxBodyBytes + 1);

            (await StatusOf(() => _saved.CreateRequestAsync(Tenant, User, input))).Should().Be(400);
        }

        [Fact]
        public async Task BadKind_Answers400()
        {
            var kind = Input();
            kind.Kind = "grpc";

            (await StatusOf(() => _saved.CreateRequestAsync(Tenant, User, kind))).Should().Be(400);
        }

        [Fact]
        public async Task Body_AtTheLimit_IsSaved_AndOneByteMoreIsRejected_CountedInBytes()
        {
            var atLimit = Input();
            atLimit.Body = new string('a', PlaygroundLimits.MaxBodyBytes);
            await _saved.CreateRequestAsync(Tenant, User, atLimit);

            // 3-byte characters: fewer characters than the limit, more bytes
            var tooManyBytes = Input();
            tooManyBytes.Body = new string('\u20ac', (PlaygroundLimits.MaxBodyBytes / 3) + 1);
            (await StatusOf(() => _saved.CreateRequestAsync(Tenant, User, tooManyBytes))).Should().Be(400);
        }

        [Fact]
        public async Task RequestLimit_Is200_AndTheMessageSaysWhatToDo()
        {
            PlaygroundLimits.MaxRequests.Should().Be(200);
            for (var i = 0; i < PlaygroundLimits.MaxRequests; i++) _repository.Requests.Add(new SavedRequest { Id = "r" + i, TenantId = Tenant });

            var thrown = await FluentActions.Awaiting(() => _saved.CreateRequestAsync(Tenant, User, Input())).Should().ThrowAsync<FunctionAppException>();
            thrown.Which.Message.Should().Be("This project has 200 saved requests. Delete some to save more.");
        }

        [Fact]
        public async Task Save_DropsSecretHeaders_IgnoringCaseAndSpaces_AndSetCookie()
        {
            var input = Input();
            input.Headers =
            [
                new KeyValue { Name = " AUTHORIZATION ", Value = "abc" },
                new KeyValue { Name = "Set-Cookie", Value = "a=b" },
                new KeyValue { Name = "X-BLOCKS-KEY", Value = "k" },
                new KeyValue { Name = "Accept", Value = "*/*" },
            ];

            var saved = await _saved.CreateRequestAsync(Tenant, User, input);

            saved.Headers.Select(h => h.Name).Should().Equal("Accept");
        }

        [Fact]
        public async Task Update_AlsoDropsSecretHeaders()
        {
            var created = await _saved.CreateRequestAsync(Tenant, User, Input());
            var update = new SavedRequestUpdate { Name = "x", Path = "/x", ExpectedVersion = 1, Headers = [new KeyValue { Name = "cookie", Value = "s=1" }] };

            (await _saved.UpdateRequestAsync(Tenant, User, created.Id, update)).Headers.Should().BeEmpty();
        }
    }
}
