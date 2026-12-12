using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Actions;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Playground;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;
using Workflow.DomainService.Actions;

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

        // ---------------------------------------------------------------- run one function

        private readonly Mock<IActionsRepository> _actions = new();

        private void ActionSwitch(bool function, Dictionary<string, string>? payload = null) =>
            _actions.Setup(a => a.FindAsync(OrderCreated, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ActionDefinition { Name = OrderCreated, Function = function, Payload = payload ?? new() { ["id"] = "number" } });

        private PlaygroundRunService Runs(out Mock<ITenantInboxWriter> inbox, string? deployedCommitId = "c1")
        {
            if (_actions.Setups.Count == 0) ActionSwitch(function: true);
            var tenants = new Mock<IFunctionAppTenantRepository>();
            tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, DeployedCommitId = deployedCommitId });
            var commits = new Mock<IWorkspaceCommitRepository>();
            commits.Setup(c => c.GetAsync(Tenant, "c1", It.IsAny<CancellationToken>())).ReturnsAsync(new WorkspaceCommitEntity
            {
                Id = "c1",
                Files =
                [
                    new WorkspaceFileRef { Path = "functions/notify.ts", Hash = "s1" },
                    new WorkspaceFileRef { Path = ".blocks/functions/notify.json", Hash = "h1" },
                    new WorkspaceFileRef { Path = "functions/other.ts", Hash = "s2" },
                    new WorkspaceFileRef { Path = ".blocks/functions/other.json", Hash = "h2" },
                ],
            });
            var blobs = new Mock<IWorkspaceBlobRepository>();
            blobs.Setup(b => b.GetManyAsync(Tenant, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync((string _, IEnumerable<string> hashes, CancellationToken _) =>
                new Dictionary<string, string>
                {
                    ["h1"] = """{ "triggers": ["action", "schedule"], "actions": ["order.created"], "schedules": [{ "cron": "* * * * *", "payload": { "kind": "nightly" } }] }""",
                    ["h2"] = """{ "triggers": ["http"], "actions": ["order.created"] }""",
                }.Where(p => hashes.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));
            inbox = new Mock<ITenantInboxWriter>();
            inbox.Setup(i => i.HasRoomAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            return new PlaygroundRunService(tenants.Object, commits.Object, blobs.Object, inbox.Object, Mock.Of<IFunctionAppAuditWriter>(), _actions.Object,
                NullLogger<PlaygroundRunService>.Instance);
        }

        [Fact]
        public async Task Action_NothingDeployed_Answers409_AndWritesNothing()
        {
            var runs = Runs(out var inbox, deployedCommitId: null);

            (await StatusOf(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, "{}")))).Should().Be(409);
            inbox.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Action_FunctionWithoutThatAction_Answers400()
        {
            var runs = Runs(out var inbox);

            // "other" has no action trigger; "notify" does not list this name
            (await StatusOf(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("other", OrderCreated, "{}")))).Should().Be(400);
            (await StatusOf(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", "user.created", "{}")))).Should().Be(400);
            (await StatusOf(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, "{bad")))).Should().Be(400);
            inbox.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Action_WritesExactlyOneActionItem_ForThatFunctionOnly()
        {
            var runs = Runs(out var inbox);

            var sent = await runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, """{"id":1}"""));

            sent.RequestId.Should().MatchRegex("^pg-[0-9a-f]{32}$");
            inbox.Verify(i => i.WriteAsync(Tenant, It.Is<InboxItem>(item =>
                item.FunctionId == "notify" && item.Type == "action" && item.RequestId == sent.RequestId
                && item.IdempotencyKey == "playground." + sent.RequestId && item.Payload.Contains("\"action\":\"order.created\"") && item.Payload.Contains("\"id\":1")),
                It.IsAny<CancellationToken>()), Times.Once);
            inbox.Verify(i => i.HasRoomAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
            inbox.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Action_WithTheFunctionSwitchOff_Answers409_AndWritesNothing()
        {
            ActionSwitch(function: false);
            var runs = Runs(out var inbox);

            var refused = await Assert.ThrowsAsync<FunctionAppException>(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, "{}")));

            refused.StatusCode.Should().Be(409);
            refused.Message.Should().Contain("Functions switch");
            inbox.Verify(i => i.WriteAsync(It.IsAny<string>(), It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Action_KeepsOnlyTheDeclaredFields_AndCarriesTheSignedInUserAsSender()
        {
            var runs = Runs(out var inbox);
            InboxItem? written = null;
            inbox.Setup(i => i.WriteAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>())).Callback<string, InboxItem, CancellationToken>((_, item, _) => written = item).Returns(Task.CompletedTask);
            BlocksContext.SetContext(BlocksContext.Create(Tenant, ["admin"], "u-1", true, string.Empty, "o-1", DateTime.MinValue, "user@example.com", [], "user", string.Empty, string.Empty, "secret-oauth-token", Tenant), true);
            try
            {
                await runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, """{"id":1,"secret":"x","id":2}"""));
            }
            finally
            {
                BlocksContext.SetContext(null, false);
            }

            written!.Payload.Should().Contain("\"data\":{\"id\":1}").And.NotContain("secret");
            written.Sender.Should().Contain("\"userId\":\"u-1\"").And.NotContain("secret-oauth-token");
        }

        [Fact]
        public async Task Action_WhenTheInboxIsFull_Answers503_AndWritesNothing()
        {
            var runs = Runs(out var inbox);
            inbox.Setup(i => i.HasRoomAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(false);

            (await StatusOf(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, "{}")))).Should().Be(503);
            inbox.Verify(i => i.WriteAsync(It.IsAny<string>(), It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        // Bug 2026-12-12 (dev): "Send an Action" answered a bare 500 when the tenant Redis failed; now a plain 503.
        public static TheoryData<Exception> RedisFailures() => new()
        {
            new RedisConnectionException(ConnectionFailureType.UnableToConnect, "No connection is available to service this operation: XADD"),
            new RedisTimeoutException("Timeout performing XADD", CommandStatus.Sent),
            new RedisServerException("WRONGTYPE Operation against a key holding the wrong kind of value"),
        };

        [Theory]
        [MemberData(nameof(RedisFailures))]
        public async Task Action_WhenTheInboxWriteFails_Answers503WithAPlainMessage(Exception failure)
        {
            var runs = Runs(out var inbox);
            inbox.Setup(i => i.WriteAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);

            var refused = await Assert.ThrowsAsync<FunctionAppException>(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, "{}")));

            refused.StatusCode.Should().Be(503);
            refused.Message.Should().Be("The function inbox cannot be reached right now. Nothing was sent; try again in a moment.");
        }

        [Fact]
        public async Task Action_WhenTheInboxLengthCannotBeRead_Answers503()
        {
            var runs = Runs(out var inbox);
            inbox.Setup(i => i.HasRoomAsync(Tenant, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.SocketFailure, "socket closed"));

            (await StatusOf(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, "{}")))).Should().Be(503);
            inbox.Verify(i => i.WriteAsync(It.IsAny<string>(), It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Action_WhenTheWriterLoginMayNotAdd_Answers503ThatSaysSo()
        {
            var runs = Runs(out var inbox);
            inbox.Setup(i => i.WriteAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RedisServerException("NOPERM User writer has no permissions to run the 'xadd' command"));

            var refused = await Assert.ThrowsAsync<FunctionAppException>(() => runs.SendActionAsync(Tenant, User, new PlaygroundActionBody("notify", OrderCreated, "{}")));

            refused.StatusCode.Should().Be(503);
            refused.Message.Should().Contain("writer login may not add").And.NotContain("NOPERM");
        }

        [Fact]
        public async Task Schedule_WhenTheInboxWriteFails_Answers503()
        {
            var runs = Runs(out var inbox);
            inbox.Setup(i => i.WriteAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RedisTimeoutException("Timeout performing XADD", CommandStatus.Sent));

            (await StatusOf(() => runs.RunScheduleAsync(Tenant, User, new PlaygroundScheduleBody("notify", null)))).Should().Be(503);
        }

        [Fact]
        public async Task Schedule_WritesAScheduleItem_WithTheSchedulePayload()
        {
            var runs = Runs(out var inbox);

            var sent = await runs.RunScheduleAsync(Tenant, User, new PlaygroundScheduleBody("notify", null));

            inbox.Verify(i => i.WriteAsync(Tenant, It.Is<InboxItem>(item =>
                item.FunctionId == "notify" && item.Type == "schedule" && item.RequestId == sent.RequestId && item.Payload == """{"kind":"nightly"}"""),
                It.IsAny<CancellationToken>()), Times.Once);
            inbox.Verify(i => i.HasRoomAsync(Tenant, It.IsAny<CancellationToken>()), Times.Once);
            inbox.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Schedule_MissingIndexOrTrigger_Answers400()
        {
            var runs = Runs(out var inbox);

            (await StatusOf(() => runs.RunScheduleAsync(Tenant, User, new PlaygroundScheduleBody("notify", 3)))).Should().Be(400);
            (await StatusOf(() => runs.RunScheduleAsync(Tenant, User, new PlaygroundScheduleBody("other", 0)))).Should().Be(400);
            inbox.VerifyNoOtherCalls();
        }
    }
}
