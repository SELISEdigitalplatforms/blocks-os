using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The editor endpoints on a real Mongo: batch changes (all or nothing), diff with the draft, discard of one file,
    /// restore of an old version (head race), update from head and the conflict sides.
    /// </summary>
    public sealed class WorkspaceEditorTests : IClassFixture<MongoIntegrationFixture>
    {
        private const string Orders = "functions/orders.ts";
        private const string Billing = "functions/billing/orders.ts";
        private const string Price = "lib/price.ts";
        private const string U1 = "u1";
        private const string U2 = "u2";
        private const string PriceV1 = "a\nb\nc\n";
        private readonly WorkspaceService _workspace;
        private readonly WorkspaceCommitService _commits;
        private readonly WorkspaceBatchService _batches;
        private readonly WorkspaceSyncService _sync;
        private readonly RacingCommitRepository _commitRepository;
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..10];

        public WorkspaceEditorTests(MongoIntegrationFixture mongo)
        {
            var blobs = new WorkspaceBlobRepository(mongo.DbContextProvider);
            _commitRepository = new RacingCommitRepository(new WorkspaceCommitRepository(mongo.DbContextProvider));
            var copies = new WorkingCopyRepository(mongo.DbContextProvider);
            _workspace = new WorkspaceService(blobs, _commitRepository, copies, new NoWorkspaceFileChecker());
            _commits = new WorkspaceCommitService(blobs, _commitRepository, copies, NullLogger<WorkspaceCommitService>.Instance);
            _batches = new WorkspaceBatchService(blobs, _commitRepository, copies, new NoWorkspaceFileChecker());
            _sync = new WorkspaceSyncService(blobs, _commitRepository, copies);
        }

        /// <summary>Runs <see cref="BeforeNextHeadMove"/> once, right before the next head move (another commit wins the race).</summary>
        private sealed class RacingCommitRepository(IWorkspaceCommitRepository inner) : IWorkspaceCommitRepository
        {
            public Func<Task>? BeforeNextHeadMove { get; set; }

            public Task<WorkspaceHeadEntity?> GetHeadAsync(string tenantId, CancellationToken cancellationToken = default) => inner.GetHeadAsync(tenantId, cancellationToken);
            public Task<WorkspaceCommitEntity?> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default) => inner.GetAsync(tenantId, commitId, cancellationToken);
            public Task InsertAsync(WorkspaceCommitEntity commit, CancellationToken cancellationToken = default) => inner.InsertAsync(commit, cancellationToken);
            public Task DeleteAsync(string tenantId, string commitId, CancellationToken cancellationToken = default) => inner.DeleteAsync(tenantId, commitId, cancellationToken);

            public async Task<bool> MoveHeadAsync(string tenantId, string commitId, long expectedVersion, CancellationToken cancellationToken = default)
            {
                var race = BeforeNextHeadMove;
                BeforeNextHeadMove = null;
                if (race is not null) await race();
                return await inner.MoveHeadAsync(tenantId, commitId, expectedVersion, cancellationToken);
            }

            public Task<(IReadOnlyList<WorkspaceCommitEntity> Items, long Total)> GetHistoryAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
                => inner.GetHistoryAsync(tenantId, page, size, cancellationToken);

            public Task<IReadOnlyList<WorkspaceCommitEntity>> GetWithPathAsync(string tenantId, string path, int limit, CancellationToken cancellationToken = default)
                => inner.GetWithPathAsync(tenantId, path, limit, cancellationToken);

            public Task<long> CountUpToAsync(string tenantId, DateTime createdAt, CancellationToken cancellationToken = default)
                => inner.CountUpToAsync(tenantId, createdAt, cancellationToken);
        }

        private async Task<long> VersionAsync(string user) => (await _workspace.GetWorkingCopyAsync(_tenant, user)).Version;

        private async Task<long> SaveAsync(string user, string path, string content)
            => (await _workspace.SaveFileAsync(_tenant, user, path, content, await VersionAsync(user))).Version;

        private async Task<WorkspaceCommitResult> CommitAsync(string user, string? message)
            => await _commits.CommitAsync(_tenant, user, null, message, await VersionAsync(user));

        private async Task<string> SeedAsync()
        {
            await SaveAsync(U1, Orders, "export default async () => 1;\n");
            await SaveAsync(U1, Price, PriceV1);
            return (await CommitAsync(U1, "first")).Commit!.Id;
        }

        private static async Task<FunctionAppException> Refused(Func<Task> act) => (await act.Should().ThrowAsync<FunctionAppException>()).Which;

        // ---- S1 batch ----

        [Fact]
        public async Task Batch_MovesAndSaves_InOneVersionBump()
        {
            await SeedAsync();
            var version = await VersionAsync(U1);

            var result = await _batches.ApplyAsync(_tenant, U1, version,
            [
                new WorkspaceChangeOp(WorkspaceBatchService.MoveOp, Orders, To: Billing),
                new WorkspaceChangeOp(WorkspaceBatchService.PutOp, Price, "a\nb2\nc\n"),
            ]);

            result.Version.Should().Be(version + 1);
            var copy = await _workspace.GetWorkingCopyAsync(_tenant, U1);
            copy.Files.Where(f => f.Status != WorkspaceFileStatus.Unchanged).Select(f => (f.Path, f.Status))
                .Should().BeEquivalentTo([(Billing, WorkspaceFileStatus.Added), (Orders, WorkspaceFileStatus.Deleted), (Price, WorkspaceFileStatus.Modified)]);
        }

        [Fact]
        public async Task Batch_WithOneBadOp_ChangesNothing_AndNamesTheOp()
        {
            await SeedAsync();
            var version = await VersionAsync(U1);

            var error = await Refused(() => _batches.ApplyAsync(_tenant, U1, version,
            [
                new WorkspaceChangeOp(WorkspaceBatchService.PutOp, Price, "changed\n"),
                new WorkspaceChangeOp(WorkspaceBatchService.DeleteOp, "lib/missing.ts"),
            ]));

            error.StatusCode.Should().Be(400);
            error.Message.Should().StartWith("ops[1]:");
            (await VersionAsync(U1)).Should().Be(version);
            (await _workspace.GetFileAsync(_tenant, U1, Price, null)).Content.Should().Be(PriceV1);
        }

        [Fact]
        public async Task Batch_InvalidOpOrSettings_Answers400WithTheIndex()
        {
            var version = await VersionAsync(U1);

            (await Refused(() => _batches.ApplyAsync(_tenant, U1, version, [new WorkspaceChangeOp("rename", Orders)]))).Message.Should().StartWith("ops[0]:");
            (await Refused(() => _batches.ApplyAsync(_tenant, U1, version,
            [
                new WorkspaceChangeOp(WorkspaceBatchService.PutOp, Orders, "x"),
                new WorkspaceChangeOp(WorkspaceBatchService.PutOp, ".blocks/functions/orders.json", """{ "timeoutMs": 1000 }"""),
            ]))).Message.Should().StartWith("ops[1]:");
        }

        [Fact]
        public async Task Batch_OverTheLimits_IsRefused()
        {
            var version = await VersionAsync(U1);
            var tooMany = Enumerable.Range(0, WorkspaceBatchService.MaxOps + 1).Select(i => new WorkspaceChangeOp(WorkspaceBatchService.PutOp, $"lib/f{i}.ts", "x")).ToList();
            var big = new string('x', 500 * 1024);
            var tooBig = Enumerable.Range(0, 5).Select(i => new WorkspaceChangeOp(WorkspaceBatchService.PutOp, $"lib/b{i}.ts", big)).ToList();

            (await Refused(() => _batches.ApplyAsync(_tenant, U1, version, tooMany))).StatusCode.Should().Be(400);
            (await Refused(() => _batches.ApplyAsync(_tenant, U1, version, tooBig))).StatusCode.Should().Be(413);
        }

        [Fact]
        public async Task Batch_OnAStaleVersion_Answers409()
        {
            var version = await SaveAsync(U1, Orders, "v1");

            var error = await Refused(() => _batches.ApplyAsync(_tenant, U1, version - 1, [new WorkspaceChangeOp(WorkspaceBatchService.PutOp, Orders, "v2")]));

            error.StatusCode.Should().Be(409);
        }

        // ---- S2 diff ----

        [Fact]
        public async Task Diff_ACommitAgainstTheDraft_WithPathAndSummary()
        {
            var first = await SeedAsync();
            await SaveAsync(U1, Price, "a\nb2\nc\n");
            await SaveAsync(U1, Orders, "export default async () => 2;\n");

            var one = await _workspace.DiffAsync(_tenant, U1, new WorkspaceDiffQuery(first, WorkspaceService.DraftId, Price));
            var summary = await _workspace.DiffSummaryAsync(_tenant, U1, new WorkspaceDiffQuery(WorkspaceService.DraftId, first));

            one.Should().ContainSingle().Which.NewContent.Should().Be("a\nb2\nc\n");
            summary.Should().BeEquivalentTo([new WorkspaceDiffSummaryEntry(Orders, WorkspaceFileStatus.Modified), new WorkspaceDiffSummaryEntry(Price, WorkspaceFileStatus.Modified)]);
        }

        // ---- S3 discard ----

        [Fact]
        public async Task DiscardOneFile_OnAnEmptyWorkspace_RestoresTheDefault_AndRemovesAnAddedFile()
        {
            await SaveAsync(U1, WorkspaceDefaults.LibPath, "changed\n");
            await SaveAsync(U1, Orders, "export default async () => 1;\n");

            await _workspace.DiscardAsync(_tenant, U1, WorkspaceDefaults.LibPath, await VersionAsync(U1));
            await _workspace.DiscardAsync(_tenant, U1, Orders, await VersionAsync(U1));

            (await _workspace.GetFileAsync(_tenant, U1, WorkspaceDefaults.LibPath, null)).Content.Should().Be(WorkspaceDefaults.Lib);
            (await _workspace.GetWorkingCopyAsync(_tenant, U1)).Files.Select(f => f.Path).Should().BeEquivalentTo(WorkspaceDefaults.Files.Keys);
        }

        [Fact]
        public async Task DiscardOneFile_GoesBackToTheBaseVersion()
        {
            await SeedAsync();
            await SaveAsync(U1, Price, "changed\n");

            await _workspace.DiscardAsync(_tenant, U1, Price, null);

            (await _workspace.GetFileAsync(_tenant, U1, Price, null)).Content.Should().Be(PriceV1);
        }

        [Fact]
        public async Task DiscardAll_OnAStaleVersion_Answers409_AndKeepsTheCopy()
        {
            var version = await SaveAsync(U1, Orders, "v1");

            (await Refused(() => _workspace.DiscardAsync(_tenant, U1, null, version - 1))).StatusCode.Should().Be(409);
            (await _workspace.DiscardAsync(_tenant, U1, null, version)).Should().Be(0);
            (await VersionAsync(U1)).Should().Be(0);
        }

        // ---- S4 commit message, restore version, update, conflicts ----

        [Fact]
        public async Task Commit_WithoutAMessage_IsStoredWithAnEmptyMessage()
        {
            await SaveAsync(U1, Orders, "x");

            var result = await CommitAsync(U1, null);

            result.Commit!.Message.Should().BeEmpty();
        }

        [Fact]
        public async Task RestoreVersion_MakesANewHead_MovesTheCleanCopy_AndLeavesOtherDrafts()
        {
            var first = await SeedAsync();
            await SaveAsync(U1, Price, "second\n");
            await CommitAsync(U1, "second");
            await SaveAsync(U2, Orders, "u2 draft");

            var result = await _commits.RestoreVersionAsync(_tenant, U1, null, first, null);

            result.Commit!.Message.Should().StartWith("Restore version");
            var mine = await _workspace.GetWorkingCopyAsync(_tenant, U1);
            mine.BaseCommitId.Should().Be(result.Commit.Id);
            mine.Behind.Should().BeFalse();
            (await _workspace.GetFileAsync(_tenant, U1, Price, null)).Content.Should().Be(PriceV1);
            (await _workspace.GetFileAsync(_tenant, U2, Orders, null)).Content.Should().Be("u2 draft");
            (await _workspace.GetWorkingCopyAsync(_tenant, U2)).Behind.Should().BeTrue();
        }

        [Fact]
        public async Task RestoreVersion_OfTheHeadOrAnUnknownCommit_IsRefused()
        {
            var head = await SeedAsync();

            (await Refused(() => _commits.RestoreVersionAsync(_tenant, U1, null, head, null))).StatusCode.Should().Be(400);
            (await Refused(() => _commits.RestoreVersionAsync(_tenant, U1, null, "nope", null))).StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task RestoreVersion_ThatLosesTheHeadRace_TriesAgainOnTheNewHead()
        {
            var first = await SeedAsync();
            await SaveAsync(U1, Price, "second\n");
            await CommitAsync(U1, "second");
            await SaveAsync(U2, Orders, "export default async () => 9;\n");
            var u2Version = await VersionAsync(U2);
            string? racer = null;
            _commitRepository.BeforeNextHeadMove = async () => racer = (await _commits.CommitAsync(_tenant, U2, null, "racer", u2Version)).Commit!.Id;

            var restored = await _commits.RestoreVersionAsync(_tenant, U1, null, first, null);

            racer.Should().NotBeNull();
            restored.Commit!.ParentId.Should().Be(racer);
            (await _commitRepository.GetHeadAsync(_tenant))!.CommitId.Should().Be(restored.Commit.Id);
        }

        [Fact]
        public async Task Update_MergesTheHead_KeepsConflictSides_AndResolveClearsThem()
        {
            var first = await SeedAsync();
            await SaveAsync(U1, Price, "a\nmine\nc\n");
            await SaveAsync(U2, Price, "a\ntheirs\nc\n");
            var theirs = (await CommitAsync(U2, "theirs")).Commit!.Id;

            var update = await _sync.UpdateAsync(_tenant, U1, await VersionAsync(U1));

            update.Conflicts.Should().Equal(Price);
            var conflict = await _sync.GetConflictAsync(_tenant, U1, Price);
            conflict.Should().BeEquivalentTo(new { BaseCommitId = first, TheirsCommitId = theirs, Base = PriceV1, Theirs = "a\ntheirs\nc\n", Yours = "a\nmine\nc\n" });
            conflict.Merged.Should().Contain(ThreeWayMerge.YoursMarker);
            (await _workspace.GetWorkingCopyAsync(_tenant, U1)).Behind.Should().BeFalse();

            await SaveAsync(U1, Price, "a\nboth\nc\n");
            (await Refused(() => _sync.GetConflictAsync(_tenant, U1, Price))).StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task Update_OnAStaleVersion_Answers409()
        {
            await SeedAsync();
            var version = await SaveAsync(U1, Price, "x\n");

            (await Refused(() => _sync.UpdateAsync(_tenant, U1, version - 1))).StatusCode.Should().Be(409);
        }

        // ---- a head or draft that names a commit no longer stored ----

        [Fact]
        public async Task HeadOnAMissingCommit_OpensWithTheDefaultFiles_AndTheNextCommitMovesTheHead()
        {
            var lost = await SeedAsync();
            await _commitRepository.DeleteAsync(_tenant, lost);

            var copy = await _workspace.GetWorkingCopyAsync(_tenant, U2);

            copy.Notice.Should().Be(WorkspaceDrafts.HeadCommitMissing);
            copy.HeadCommitId.Should().BeNull();
            copy.Files.Select(f => f.Path).Should().BeEquivalentTo(WorkspaceDefaults.Files.Keys);
            await SaveAsync(U2, Orders, "u2 after the loss");
            var next = (await CommitAsync(U2, "after the loss")).Commit!;
            (await _commitRepository.GetHeadAsync(_tenant))!.CommitId.Should().Be(next.Id);
        }

        [Fact]
        public async Task DraftOnAMissingBase_OpensOnTheHead_KeepsTheEdits_AndCommits()
        {
            var lost = await SeedAsync();
            await SaveAsync(U2, Orders, "u2 draft");
            await SaveAsync(U1, Price, "second\n");
            var head = (await CommitAsync(U1, "second")).Commit!.Id;
            await _commitRepository.DeleteAsync(_tenant, lost);

            var copy = await _workspace.GetWorkingCopyAsync(_tenant, U2);

            copy.Notice.Should().Be(WorkspaceDrafts.BaseCommitMissing);
            copy.BaseCommitId.Should().Be(head);
            (await _workspace.GetFileAsync(_tenant, U2, Orders, null)).Content.Should().Be("u2 draft");
            (await CommitAsync(U2, "after the loss")).Commit!.ParentId.Should().Be(head);
        }
    }
}
