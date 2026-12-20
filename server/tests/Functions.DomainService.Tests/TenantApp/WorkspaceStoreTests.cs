using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The git-like workspace on a real Mongo: optimistic concurrency, concurrent commits, merge conflicts and history.</summary>
    public sealed class WorkspaceStoreTests : IClassFixture<MongoIntegrationFixture>
    {
        private const string Orders = "functions/orders.ts";
        private const string Price = "lib/price.ts";
        private const string U1 = "u1";
        private const string U2 = "u2";
        private const string U3 = "u3";
        private const string PriceV1 = "a\nb\nc\n";
        private readonly WorkspaceService _workspace;
        private readonly WorkspaceCommitService _commits;
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..10];

        public WorkspaceStoreTests(MongoIntegrationFixture mongo)
        {
            var blobs = new WorkspaceBlobRepository(mongo.DbContextProvider);
            var commits = new WorkspaceCommitRepository(mongo.DbContextProvider);
            var copies = new WorkingCopyRepository(mongo.DbContextProvider);
            _workspace = new WorkspaceService(blobs, commits, copies, new NoWorkspaceFileChecker());
            _commits = new WorkspaceCommitService(blobs, commits, copies, NullLogger<WorkspaceCommitService>.Instance);
        }

        private async Task<long> SaveAsync(string user, string path, string content)
        {
            var copy = await _workspace.GetWorkingCopyAsync(_tenant, user);
            return (await _workspace.SaveFileAsync(_tenant, user, path, content, copy.Version)).Version;
        }

        private async Task<WorkspaceCommitResult> CommitAsync(string user, string message)
            => await _commits.CommitAsync(_tenant, user, null, message, (await _workspace.GetWorkingCopyAsync(_tenant, user)).Version);

        private async Task SeedAsync()
        {
            await SaveAsync(U1, Orders, "export default async () => 1;\n");
            await SaveAsync(U1, Price, PriceV1);
            (await CommitAsync(U1, "first")).Committed.Should().BeTrue();
        }

        [Fact]
        public async Task NewWorkspace_StartsWithTheDefaultFiles_AsUncommittedAdds()
        {
            var copy = await _workspace.GetWorkingCopyAsync(_tenant, U1);

            copy.Files.Select(f => f.Path).Should().BeEquivalentTo(WorkspaceDefaults.Files.Keys);
            copy.Files.Should().OnlyContain(f => f.Status == WorkspaceFileStatus.Added);
            (await _workspace.GetFileAsync(_tenant, U1, WorkspaceDefaults.MiddlewarePath, null)).Content.Should().Be(WorkspaceDefaults.Middleware);
        }

        [Fact]
        public async Task SecondFileWithTheSameFunctionId_InAnotherFolder_IsRefused()
        {
            var version = await SaveAsync(U1, "functions/orders/create-order.ts", "export default async () => 1;\n");

            var act = () => _workspace.SaveFileAsync(_tenant, U1, "functions/billing/create-order.ts", "x", version);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task SaveOnAStaleVersion_IsRefusedWith409()
        {
            var version = await SaveAsync(U1, Orders, "v1");

            var act = () => _workspace.SaveFileAsync(_tenant, U1, Orders, "v2", version - 1);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(409);
        }

        [Fact]
        public async Task ConcurrentCommitsOfDifferentFiles_BothLand_AndTheHeadHoldsBoth()
        {
            await SeedAsync();
            await SaveAsync(U1, Orders, "export default async () => 2;\n");
            await SaveAsync(U2, Price, "a\nB\nc\n");

            var results = await Task.WhenAll(CommitAsync(U1, "orders"), CommitAsync(U2, "price"));

            results.Should().OnlyContain(r => r.Committed);
            var head = await _workspace.GetFileAsync(_tenant, U3, Price, null);
            head.Content.Should().Be("a\nB\nc\n");
            (await _workspace.GetFileAsync(_tenant, U3, Orders, null)).Content.Should().Contain("2");
        }

        [Fact]
        public async Task ConflictingCommit_LeavesMarkersInTheWorkingCopy_AndIsRefusedUntilResolved()
        {
            await SeedAsync();
            await SaveAsync(U1, Price, "a\nmine\nc\n");
            await SaveAsync(U2, Price, "a\ntheirs\nc\n");
            (await CommitAsync(U2, "theirs")).Committed.Should().BeTrue();

            var result = await CommitAsync(U1, "mine");

            result.Committed.Should().BeFalse();
            result.Conflicts.Should().Equal(Price);
            var merged = await _workspace.GetFileAsync(_tenant, U1, Price, null);
            merged.Content.Should().Contain(ThreeWayMerge.YoursMarker).And.Contain("mine").And.Contain("theirs");

            var again = () => CommitAsync(U1, "still conflicted");
            (await again.Should().ThrowAsync<FunctionAppException>()).Which.Code.Should().Be(FunctionAppCodes.MergeConflict);

            await SaveAsync(U1, Price, "a\nboth\nc\n");
            (await CommitAsync(U1, "resolved")).Committed.Should().BeTrue();
        }

        [Fact]
        public async Task HistoryWithPath_ListsOnlyCommitsThatChangedThatFile()
        {
            await SeedAsync();
            await SaveAsync(U1, Price, "a\nb2\nc\n");
            await CommitAsync(U1, "price only");
            await SaveAsync(U1, Orders, "export default async () => 3;\n");
            await CommitAsync(U1, "orders only");

            var (items, total) = await _commits.GetHistoryAsync(_tenant, 0, 20, Price);

            total.Should().Be(2);
            items.Select(c => c.Message).Should().Equal("price only", "first");
        }

        [Fact]
        public async Task History_CountsTheFilesOfEachVersion()
        {
            await SeedAsync();

            var (items, _) = await _commits.GetHistoryAsync(_tenant, 0, 20, null);
            var full = await _commits.GetAsync(_tenant, items[0].Id);

            full.FileCount.Should().BeGreaterThan(0);
            items[0].FileCount.Should().Be(full.FileCount);
        }

        [Fact]
        public async Task CommitOfAnUntouchedNewWorkspace_StoresTheDefaultFilesAndMovesTheHead()
        {
            var result = await _commits.CommitAsync(_tenant, U1, null, "start", 0);

            result.Committed.Should().BeTrue();
            result.Version.Should().Be(1);
            result.Commit!.FileCount.Should().Be(WorkspaceDefaults.Files.Count);
            var copy = await _workspace.GetWorkingCopyAsync(_tenant, U1);
            copy.BaseCommitId.Should().Be(result.Commit.Id);
            copy.Files.Select(f => f.Path).Should().BeEquivalentTo(WorkspaceDefaults.Files.Keys);
            copy.Files.Should().OnlyContain(f => f.Status == WorkspaceFileStatus.Unchanged);
        }

        [Fact]
        public async Task CommitOfAnUntouchedNewWorkspace_OnAWrongVersion_IsAConflict()
        {
            var act = () => _commits.CommitAsync(_tenant, U1, null, "start", 3);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(409);
        }

        [Fact]
        public async Task CommitWithNoStoredCopy_OnAHeadWithoutEdits_HasNoChanges()
        {
            await SeedAsync();

            var act = () => _commits.CommitAsync(_tenant, U2, null, "nothing", 0);

            var error = (await act.Should().ThrowAsync<FunctionAppException>()).Which;
            error.StatusCode.Should().Be(400);
            error.Message.Should().Contain("no changes");
        }

        [Fact]
        public async Task CommitWithoutChanges_IsRefused()
        {
            await SeedAsync();
            await SaveAsync(U1, Price, PriceV1);

            var act = () => CommitAsync(U1, "nothing");

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task Restore_PutsAnOldCommitIntoTheWorkingCopy()
        {
            await SeedAsync();
            var first = (await _workspace.GetWorkingCopyAsync(_tenant, U1)).BaseCommitId!;
            await SaveAsync(U1, Price, "changed\n");
            await CommitAsync(U1, "second");

            var version = (await _workspace.GetWorkingCopyAsync(_tenant, U1)).Version;
            await _workspace.RestoreAsync(_tenant, U1, first, Price, version);

            (await _workspace.GetFileAsync(_tenant, U1, Price, null)).Content.Should().Be(PriceV1);
            (await _workspace.DiffAsync(_tenant, U1, new WorkspaceDiffQuery())).Should().ContainSingle(d => d.Path == Price && d.Status == WorkspaceFileStatus.Modified);
        }
    }
}
