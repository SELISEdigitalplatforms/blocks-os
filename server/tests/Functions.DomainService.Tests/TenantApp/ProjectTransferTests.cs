using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Transfer;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Export and import of a whole project on a real Mongo: what each export holds (names, never values), the refusals of
    /// an untrusted zip, who may import from where, the review tied to user, project and draft, and how the apply honours
    /// the choices (include, conflicts, files only here, packages, settings and permissions).
    /// </summary>
    public sealed class ProjectTransferTests : IClassFixture<MongoIntegrationFixture>
    {
        private const string U1 = "u1";
        private const string U2 = "u2";
        private const string Orders = "functions/orders.ts";
        private const string Refund = "functions/refund.ts";
        private const string Price = "lib/price.ts";
        private const string OrdersSettings = ".blocks/functions/orders.json";
        private const string RefundSettings = ".blocks/functions/refund.json";
        private const string PackageJson = "package.json";
        private const string SecretValue = "super-secret-value-123";
        private const string Lock = """{ "lockfileVersion": 3, "packages": {} }""";
        private const string Source = "SOURCE1";

        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..10];
        private readonly WorkspaceService _workspace;
        private readonly WorkspaceCommitService _commits;
        private readonly FunctionAppLockfileRepository _lockfiles;
        private readonly FakeDirectory _directory = new();
        private readonly FakePreviews _previews = new();
        private readonly Mock<IFunctionAppConfigService> _config = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();
        private readonly Mock<IFunctionPermissionService> _permissions = new();
        private readonly FunctionExportService _export;
        private readonly FunctionImportService _import;
        private readonly FunctionImportApplyService _apply;

        public ProjectTransferTests(MongoIntegrationFixture mongo)
        {
            var blobs = new WorkspaceBlobRepository(mongo.DbContextProvider);
            var commits = new WorkspaceCommitRepository(mongo.DbContextProvider);
            var copies = new WorkingCopyRepository(mongo.DbContextProvider);
            _workspace = new WorkspaceService(blobs, commits, copies, new NoWorkspaceFileChecker());
            _commits = new WorkspaceCommitService(blobs, commits, copies, NullLogger<WorkspaceCommitService>.Instance);
            _lockfiles = new FunctionAppLockfileRepository(mongo.DbContextProvider);
            var reader = new TransferReader(blobs, commits, copies);
            var writer = new WorkspaceImportWriter(blobs, commits, copies, new NoWorkspaceFileChecker(), _permissions.Object);
            _export = new FunctionExportService(reader, _lockfiles, _directory, _audit.Object);
            _import = new FunctionImportService(reader, _directory, _previews, _config.Object);
            _apply = new FunctionImportApplyService(reader, _previews, writer, _audit.Object);
            _directory.Names[_tenant] = "Order Hub";
            _config.Setup(c => c.GetStatusAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string? names, string? secrets, CancellationToken _) => new FunctionAppConfigStatus(
                    Split(names).ToDictionary(n => n, n => new ConfigNameStatus(n == "API_URL")),
                    Split(secrets).ToDictionary(n => n, _ => new ConfigNameStatus(false, SecretReason.Missing))));
        }

        private static string[] Split(string? list) => (list ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);

        // ------------------------------------------------------------------ helpers

        private async Task<long> SaveAsync(string user, string path, string content)
        {
            var copy = await _workspace.GetWorkingCopyAsync(_tenant, user);
            return (await _workspace.SaveFileAsync(_tenant, user, path, content, copy.Version)).Version;
        }

        private async Task<string> CommitAsync(string user, string message)
        {
            var result = await _commits.CommitAsync(_tenant, user, null, message, (await _workspace.GetWorkingCopyAsync(_tenant, user)).Version);
            return result.Commit!.Id;
        }

        private async Task<string> ContentAsync(string user, string path) => (await _workspace.GetFileAsync(_tenant, user, path, null)).Content;

        private async Task<bool> HasFileAsync(string user, string path)
            => (await _workspace.GetWorkingCopyAsync(_tenant, user)).Files.Any(f => f.Path == path && f.Status != WorkspaceFileStatus.Deleted);

        private static byte[] Zip(Dictionary<string, string> entries, string? linkName = null)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, content) in entries)
                {
                    var entry = zip.CreateEntry(name);
                    if (name == linkName) entry.ExternalAttributes = 0xA1FF << 16;
                    using var stream = entry.Open();
                    stream.Write(Encoding.UTF8.GetBytes(content));
                }
            }
            return buffer.ToArray();
        }

        private static Dictionary<string, string> Export(Dictionary<string, string> files, int format = 1, string[]? configNames = null)
        {
            var manifest = new JsonObject
            {
                ["format"] = format,
                ["projectName"] = "Shop API",
                ["source"] = "live",
                ["version"] = 7,
                ["configNames"] = new JsonArray([.. (configNames ?? []).Select(n => (JsonNode)n)]),
                ["secretNames"] = new JsonArray("REFUND_KEY"),
            };
            return new Dictionary<string, string>(files) { [TransferZip.ManifestFile] = manifest.ToJsonString() };
        }

        private Task<ImportPreview> PreviewAsync(string user, Dictionary<string, string> entries)
        {
            var bytes = Zip(entries);
            return _import.PreviewZipAsync(_tenant, user, new MemoryStream(bytes), bytes.Length, "shop-api.zip");
        }

        private static Dictionary<string, string> Unzip(byte[] zip)
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            return archive.Entries.ToDictionary(e => e.FullName, e =>
            {
                using var reader = new StreamReader(e.Open());
                return reader.ReadToEnd();
            });
        }

        private static async Task<FunctionAppException> Refused(Func<Task> act) => (await act.Should().ThrowAsync<FunctionAppException>()).Which;

        private static FunctionAppException ReadRefused(byte[] zip, long? length = null)
        {
            var act = () => TransferZip.Read(new MemoryStream(zip), length ?? zip.Length);
            return act.Should().Throw<FunctionAppException>().Which;
        }

        // ------------------------------------------------------------------ export

        [Fact]
        public async Task Export_EachVersionKind_HoldsItsFiles_LockfileAndNamesOnly_NeverValues()
        {
            await SaveAsync(U1, Orders, "v1");
            await SaveAsync(U1, OrdersSettings, """{ "visibility": "public" }""");
            var first = await CommitAsync(U1, "first");
            await SaveAsync(U1, Orders, "v2");
            var second = await CommitAsync(U1, "second");
            await SaveAsync(U1, Orders, "draft");
            await _lockfiles.SetAsync(_tenant, Lock, null);
            _directory.Apps[_tenant] = new FunctionAppTenantEntity
            {
                TenantId = _tenant, DeployedCommitId = first, Config = new() { ["API_URL"] = SecretValue }, SecretNames = ["STRIPE_KEY"],
            };

            var draft = await _export.ExportAsync(_tenant, U1, "draft");
            var live = await _export.ExportAsync(_tenant, U1, "live");
            var version = await _export.ExportAsync(_tenant, U1, second);

            Unzip(draft.Content)[Orders].Should().Be("draft");
            Unzip(live.Content)[Orders].Should().Be("v1");
            Unzip(version.Content)[Orders].Should().Be("v2");
            live.FileName.Should().StartWith("order-hub-live-v1-").And.EndWith(".zip");
            version.FileName.Should().StartWith("order-hub-v2-");
            draft.FileName.Should().StartWith("order-hub-draft-");
            var files = Unzip(live.Content);
            files[OrdersSettings].Should().Contain("public");
            files[TransferZip.LockfileName].Should().Be(Lock);
            var manifest = JsonNode.Parse(files[TransferZip.ManifestFile])!;
            manifest["format"]!.GetValue<int>().Should().Be(1);
            manifest["configNames"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("API_URL");
            manifest["secretNames"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("STRIPE_KEY");
            Encoding.UTF8.GetString(draft.Content).Should().NotContain(SecretValue);
            files.Values.Should().NotContain(v => v.Contains(SecretValue, StringComparison.Ordinal));
            _audit.Verify(a => a.WriteAsync(_tenant, "project.export", U1, It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
        }

        [Fact]
        public async Task Export_Live_WhenNothingIsLive_Is404()
        {
            (await Refused(() => _export.SummaryAsync(_tenant, U1, "live"))).StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task Export_UnknownVersion_Is404()
        {
            (await Refused(() => _export.ExportAsync(_tenant, U1, "nope"))).StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task ExportZip_ImportsBackIntoAnotherDraft_WithoutChanges()
        {
            await SaveAsync(U1, Orders, "v1");
            var zip = (await _export.ExportAsync(_tenant, U1, "draft")).Content;

            var preview = await _import.PreviewZipAsync(_tenant, U1, new MemoryStream(zip), zip.Length, "x.zip");

            preview.Files.Should().NotContain(f => f.Status != ImportFileStatus.OnlyHere, "the draft already holds every exported file");
        }

        // ------------------------------------------------------------------ zip refusals (untrusted input)

        [Theory]
        [InlineData("../functions/evil.ts", "Unsafe path")]
        [InlineData("/etc/passwd", "Unsafe path")]
        [InlineData("functions\\evil.ts", "Unsafe path")]
        [InlineData("C:/evil.ts", "Unsafe path")]
        [InlineData("functions/./evil.ts", "Unsafe path")]
        [InlineData("src/evil.ts", "not allowed in an export")]
        [InlineData("functions/evil.js", "not allowed in an export")]
        public void Read_RefusesUnsafeOrUnknownPaths(string path, string reason)
        {
            var error = ReadRefused(Zip(Export(new() { [Orders] = "x", [path] = "y" })));

            error.StatusCode.Should().Be(400);
            error.Message.Should().Contain(reason);
        }

        [Fact]
        public void Read_RefusesALink()
        {
            ReadRefused(Zip(Export(new() { [Orders] = "x", [Price] = "/etc/passwd" }), linkName: Price)).Message.Should().Contain("link");
        }

        [Fact]
        public void Read_RefusesWhatIsNotAZip_AnEmptyFile_AndTooLarge()
        {
            ReadRefused(Encoding.UTF8.GetBytes("plain text")).Message.Should().Contain("not a zip");
            ReadRefused([], 0).Message.Should().Contain("empty");
            ReadRefused([1], TransferZip.MaxZipBytes + 1).StatusCode.Should().Be(413);
        }

        [Fact]
        public void Read_RefusesMoreThan500Files()
        {
            var files = Enumerable.Range(0, TransferZip.MaxEntries + 1).ToDictionary(i => $"lib/f{i}.ts", _ => "x");

            ReadRefused(Zip(Export(files))).Message.Should().Contain("more than 500 files");
        }

        [Fact]
        public void Read_RefusesAFileOverTheWorkspaceFileLimit_ReadFromTheData()
        {
            var big = new string('a', WorkspacePathRules.MaxFileBytes + 1);

            ReadRefused(Zip(Export(new() { [Orders] = big }))).Message.Should().Contain("larger than 512 KiB");
        }

        [Fact]
        public void Read_RefusesANewerFormat_AMissingManifest_AndNoFiles()
        {
            ReadRefused(Zip(Export(new() { [Orders] = "x" }, format: 2))).Message.Should().Contain("newer version");
            ReadRefused(Zip(new() { [Orders] = "x" })).Message.Should().Contain("Not an export");
            ReadRefused(Zip(Export([]))).Message.Should().Contain("no files");
        }

        [Fact]
        public void Read_RefusesPathsThatDifferOnlyInLetterCase()
        {
            ReadRefused(Zip(Export(new() { ["lib/Price.ts"] = "a", [Price] = "b" }))).Message.Should().Contain("letter case");
        }

        [Fact]
        public void Read_RefusesTextThatIsNotUtf8()
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var s = zip.CreateEntry(Orders).Open()) s.Write([0xff, 0xfe, 0x00, 0xc3]);
                using var m = new StreamWriter(zip.CreateEntry(TransferZip.ManifestFile).Open());
                m.Write("""{ "format": 1 }""");
            }

            ReadRefused(buffer.ToArray()).Message.Should().Contain("not UTF-8");
        }

        [Fact]
        public async Task Preview_RefusesInvalidSettings_WithTheSameRuleAsASave()
        {
            var error = await Refused(() => PreviewAsync(U1, Export(new() { [Orders] = "x", [OrdersSettings] = """{ "visibility": "everyone" }""" })));

            error.StatusCode.Should().Be(400);
            error.Message.Should().Contain(OrdersSettings).And.Contain("visibility is public or private");
        }

        [Fact]
        public async Task Preview_RefusesACaseOnlyClashWithTheDraft()
        {
            await SaveAsync(U1, Price, "mine");

            (await Refused(() => PreviewAsync(U1, Export(new() { ["lib/PRICE.ts"] = "x" })))).Message.Should().Contain("letter case");
        }

        // ------------------------------------------------------------------ review

        [Fact]
        public async Task Preview_ListsNewChangedOnlyHereAndConflicts_PackagesSettingsAndMissingNames()
        {
            await SaveAsync(U1, Orders, "a\nb\n");
            await SaveAsync(U1, Price, "p1\n");
            await SaveAsync(U1, PackageJson, """{ "dependencies": { "stripe": "14.2.0", "date-fns": "4.1.0" } }""");
            await SaveAsync(U1, OrdersSettings, """{ "visibility": "private" }""");
            await CommitAsync(U1, "base");
            await SaveAsync(U1, Price, "p-mine\n");

            var preview = await PreviewAsync(U1, Export(new()
            {
                [Orders] = "a\nb\nc\n",
                [Price] = "p-theirs\n",
                [Refund] = "r\n",
                [RefundSettings] = """{ "access": { "resource": "fn::refund::call" } }""",
                [OrdersSettings] = """{ "visibility": "public" }""",
                [PackageJson] = """{ "dependencies": { "stripe": "14.5.1", "date-fns": "3.6.0", "zod": "3.23.8" } }""",
            }, configNames: ["API_URL", "COUPON_TTL"]));

            preview.ProjectName.Should().Be("Order Hub");
            preview.Source.Label.Should().Be("Shop API");
            preview.Files.Should().ContainSingle(f => f.Path == Orders && f.Status == ImportFileStatus.Changed && !f.Conflict && f.Additions == 1 && f.Deletions == 0);
            preview.Files.Should().ContainSingle(f => f.Path == Price && f.Conflict);
            preview.Files.Should().ContainSingle(f => f.Path == Refund && f.Status == ImportFileStatus.New);
            preview.Files.Should().ContainSingle(f => f.Path == "middleware/default.ts" && f.Status == ImportFileStatus.OnlyHere);
            preview.Files.Should().NotContain(f => f.Path == PackageJson);
            preview.Packages.Select(p => (p.Name, p.Kind)).Should().BeEquivalentTo(new[]
            {
                ("date-fns", ImportPackageKind.Older), ("stripe", ImportPackageKind.Update), ("zod", ImportPackageKind.Add),
            });
            var orders = preview.Settings.Single(s => s.FunctionId == "orders");
            orders.AccessLooser.Should().BeTrue();
            orders.AccessBefore.Should().Be("signed-in");
            orders.AccessAfter.Should().Be("public");
            var refund = preview.Settings.Single(s => s.FunctionId == "refund");
            refund.IsNew.Should().BeTrue();
            refund.NewPermission.Should().Be("fn::refund::call");
            preview.Names.Should().BeEquivalentTo(new[]
            {
                new ImportNameEntry("API_URL", "config", false), new ImportNameEntry("COUPON_TTL", "config", true), new ImportNameEntry("REFUND_KEY", "secret", true),
            });
        }

        [Fact]
        public async Task Preview_IsRefusedWhileTheDraftHasOpenConflictMarkers()
        {
            await SaveAsync(U1, Price, "a\nb\nc\n");
            await CommitAsync(U1, "base");
            await SaveAsync(U1, Price, "a\nmine\nc\n");
            await SaveAsync(U2, Price, "a\ntheirs\nc\n");
            await CommitAsync(U2, "theirs");
            await _commits.CommitAsync(_tenant, U1, null, "mine", (await _workspace.GetWorkingCopyAsync(_tenant, U1)).Version);

            var error = await Refused(() => PreviewAsync(U1, Export(new() { [Orders] = "x" })));

            error.Code.Should().Be(FunctionAppCodes.MergeConflict);
        }

        [Fact]
        public async Task Review_IsTiedToItsUser_ItsProject_AndExpires()
        {
            var preview = await PreviewAsync(U1, Export(new() { [Orders] = "x" }));

            (await Refused(() => _import.GetFileAsync(_tenant, U2, preview.PreviewId, Orders))).StatusCode.Should().Be(404);
            (await Refused(() => _apply.ApplyAsync(_tenant, U2, preview.PreviewId, new ImportApplyRequest(null, null, false)))).StatusCode.Should().Be(404);
            (await Refused(() => _apply.ApplyAsync("OTHERTENANT", U1, preview.PreviewId, new ImportApplyRequest(null, null, false)))).StatusCode.Should().Be(404);

            _previews.Expire(preview.PreviewId);
            (await Refused(() => _import.GetFileAsync(_tenant, U1, preview.PreviewId, Orders))).StatusCode.Should().Be(404);
        }

        [Fact]
        public async Task Apply_WhenTheDraftChangedAfterTheReview_IsRefused_AndChangesNothing()
        {
            var preview = await PreviewAsync(U1, Export(new() { [Orders] = "incoming" }));
            await SaveAsync(U1, Price, "edited meanwhile");

            var error = await Refused(() => _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest(null, null, false)));

            error.StatusCode.Should().Be(409);
            error.Message.Should().Be(FunctionImportApplyService.DraftChanged);
            (await HasFileAsync(U1, Orders)).Should().BeFalse();
        }

        // ------------------------------------------------------------------ apply

        [Fact]
        public async Task Apply_HonoursInclude_KeepsFilesOnlyHereByDefault_AndIsUsedOnce()
        {
            await SaveAsync(U1, Price, "keep me");
            var preview = await PreviewAsync(U1, Export(new() { [Orders] = "o", [Refund] = "r" }));

            var result = await _apply.ApplyAsync(_tenant, U1, preview.PreviewId,
                new ImportApplyRequest([new ImportFileChoice(Refund, Include: false)], null, RemoveOnlyHere: false));

            result.Added.Should().Be(1);
            (await ContentAsync(U1, Orders)).Should().Be("o");
            (await HasFileAsync(U1, Refund)).Should().BeFalse();
            (await ContentAsync(U1, Price)).Should().Be("keep me");
            (await Refused(() => _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest(null, null, false)))).StatusCode.Should().Be(404);
            _audit.Verify(a => a.WriteAsync(_tenant, "project.import", U1, It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Apply_RemoveFilesNotInTheImport_RemovesOnlyThoseNotTurnedOff()
        {
            await SaveAsync(U1, Price, "only here");
            var preview = await PreviewAsync(U1, Export(new() { [Orders] = "o" }));

            await _apply.ApplyAsync(_tenant, U1, preview.PreviewId,
                new ImportApplyRequest([new ImportFileChoice("init.ts", Include: false)], null, RemoveOnlyHere: true));

            (await HasFileAsync(U1, Price)).Should().BeFalse();
            (await HasFileAsync(U1, "init.ts")).Should().BeTrue();
        }

        [Fact]
        public async Task Apply_ConflictsNeedAResolution_KeepMineAndTakeIncomingAreHonoured()
        {
            await SaveAsync(U1, Orders, "o-base\n");
            await SaveAsync(U1, Price, "p-base\n");
            await CommitAsync(U1, "base");
            await SaveAsync(U1, Orders, "o-mine\n");
            await SaveAsync(U1, Price, "p-mine\n");
            var preview = await PreviewAsync(U1, Export(new() { [Orders] = "o-theirs\n", [Price] = "p-theirs\n" }));
            preview.Files.Where(f => f.Conflict).Select(f => f.Path).Should().BeEquivalentTo(Orders, Price);

            var unresolved = await Refused(() => _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest([new ImportFileChoice(Orders, Resolution: "mine")], null, false)));
            unresolved.Message.Should().Contain("Resolve every conflict").And.Contain(Price);

            var result = await _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest(
                [new ImportFileChoice(Orders, Resolution: "mine"), new ImportFileChoice(Price, Resolution: "incoming")], null, false));

            result.ConflictsResolved.Should().Be(2);
            (await ContentAsync(U1, Orders)).Should().Be("o-mine\n");
            (await ContentAsync(U1, Price)).Should().Be("p-theirs\n");
        }

        [Fact]
        public async Task Apply_EditBoth_WritesConflictMarkers_AndTheDraftKeepsTheConflictUntilFixed()
        {
            await SaveAsync(U1, Price, "a\nb\nc\n");
            await CommitAsync(U1, "base");
            await SaveAsync(U1, Price, "a\nmine\nc\n");
            var preview = await PreviewAsync(U1, Export(new() { [Price] = "a\ntheirs\nc\n" }));

            var result = await _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest([new ImportFileChoice(Price, Resolution: "both")], null, false));

            result.ToEdit.Should().Equal(Price);
            var merged = await ContentAsync(U1, Price);
            merged.Should().Contain(ThreeWayMerge.YoursMarker).And.Contain("mine").And.Contain("theirs");
            (await _workspace.GetWorkingCopyAsync(_tenant, U1)).Conflicts.Should().Equal(Price);
            var copy = await _workspace.GetWorkingCopyAsync(_tenant, U1);
            (await Refused(() => _commits.CommitAsync(_tenant, U1, null, "x", copy.Version))).Code.Should().Be(FunctionAppCodes.MergeConflict);
        }

        [Fact]
        public async Task Apply_Packages_TakesNewAndNewer_KeepsOlderUnlessPicked()
        {
            await SaveAsync(U1, PackageJson, """{ "name": "app", "dependencies": { "stripe": "14.2.0", "date-fns": "4.1.0" } }""");
            var preview = await PreviewAsync(U1, Export(new()
            {
                [PackageJson] = """{ "dependencies": { "stripe": "14.5.1", "date-fns": "3.6.0", "zod": "3.23.8" } }""",
            }));

            var result = await _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest(null, null, false));

            result.Packages.Should().BeEquivalentTo("stripe", "zod");
            var json = JsonNode.Parse(await ContentAsync(U1, PackageJson))!;
            json["name"]!.GetValue<string>().Should().Be("app");
            json["dependencies"]!["stripe"]!.GetValue<string>().Should().Be("14.5.1");
            json["dependencies"]!["zod"]!.GetValue<string>().Should().Be("3.23.8");
            json["dependencies"]!["date-fns"]!.GetValue<string>().Should().Be("4.1.0");
        }

        [Fact]
        public async Task Apply_SettingsWithAResource_RegisterTheirPermissionFirst()
        {
            var preview = await PreviewAsync(U1, Export(new() { [Refund] = "r", [RefundSettings] = """{ "access": { "resource": "fn::refund::call" } }""" }));

            await _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest(null, null, false));

            _permissions.Verify(p => p.RegisterAsync(It.Is<FunctionSettingsSave>(s => s.TenantId == _tenant && s.FunctionId == "refund"), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Apply_AChoiceForAFileNotInTheImport_IsRefused()
        {
            var preview = await PreviewAsync(U1, Export(new() { [Orders] = "o" }));

            (await Refused(() => _apply.ApplyAsync(_tenant, U1, preview.PreviewId, new ImportApplyRequest([new ImportFileChoice("lib/other.ts")], null, false))))
                .Message.Should().Contain("not a file of this import");
        }

        // ------------------------------------------------------------------ from another project

        [Fact]
        public async Task FromAnotherProject_NeedsTheCallerToOpenIt_AndNeverThisProject()
        {
            (await Refused(() => _import.PreviewProjectAsync(_tenant, U1, new ImportFromProjectRequest(Source, "live")))).StatusCode.Should().Be(404);
            (await Refused(() => _import.ListVersionsAsync(_tenant, U1, Source))).StatusCode.Should().Be(404);

            _directory.Openable[U1] = [new TransferProjectView(_tenant, "Order Hub", null)];
            (await Refused(() => _import.PreviewProjectAsync(_tenant, U1, new ImportFromProjectRequest(_tenant, "live")))).StatusCode.Should().Be(400);
            (await _import.ListProjectsAsync(_tenant, U1)).Should().BeEmpty("this project is not an import source");
        }

        [Fact]
        public async Task FromAnotherProject_ReadsItsLiveVersion()
        {
            var source = "S" + Guid.NewGuid().ToString("N")[..10];
            var copy = await _workspace.GetWorkingCopyAsync(source, U1);
            await _workspace.SaveFileAsync(source, U1, Refund, "from source", copy.Version);
            var commit = await _commits.CommitAsync(source, U1, null, "s1", (await _workspace.GetWorkingCopyAsync(source, U1)).Version);
            _directory.Apps[source] = new FunctionAppTenantEntity { TenantId = source, DeployedCommitId = commit.Commit!.Id, Config = new() { ["COUPON_TTL"] = "x" } };
            _directory.Openable[U1] = [new TransferProjectView(source, "Shop API", null)];

            var versions = await _import.ListVersionsAsync(_tenant, U1, source);
            var preview = await _import.PreviewProjectAsync(_tenant, U1, new ImportFromProjectRequest(source, "live"));

            versions.Live!.Number.Should().Be(1);
            preview.Source.Label.Should().Be("Shop API · Live v1");
            preview.Files.Should().ContainSingle(f => f.Path == Refund && f.Status == ImportFileStatus.New);
            preview.Names.Should().ContainSingle(n => n.Name == "COUPON_TTL" && n.Missing);
        }

        // ------------------------------------------------------------------ fakes

        private sealed class FakeDirectory : IProjectDirectoryRepository
        {
            public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, FunctionAppTenantEntity> Apps { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, List<TransferProjectView>> Openable { get; } = new(StringComparer.Ordinal);

            public Task<IReadOnlyList<TransferProjectView>> ListOpenableAsync(string userId, CancellationToken cancellationToken = default)
                => Task.FromResult<IReadOnlyList<TransferProjectView>>(Openable.GetValueOrDefault(userId) ?? []);

            public Task<string?> GetNameAsync(string projectId, CancellationToken cancellationToken = default) => Task.FromResult(Names.GetValueOrDefault(projectId));

            public Task<FunctionAppTenantEntity?> GetFunctionAppAsync(string projectId, CancellationToken cancellationToken = default) => Task.FromResult(Apps.GetValueOrDefault(projectId));
        }

        private sealed class FakePreviews : IImportPreviewRepository
        {
            private readonly Dictionary<string, ImportPreviewEntity> _items = new(StringComparer.Ordinal);

            public void Expire(string id) => _items[id].ExpiresAt = DateTime.UtcNow.AddSeconds(-1);

            public Task InsertAsync(ImportPreviewEntity preview, CancellationToken cancellationToken = default)
            {
                _items[preview.Id] = preview;
                return Task.CompletedTask;
            }

            public Task<ImportPreviewEntity?> GetAsync(string tenantId, string previewId, CancellationToken cancellationToken = default)
                => Task.FromResult(_items.TryGetValue(previewId, out var item) && item.TenantId == tenantId ? item : null);

            public Task DeleteAsync(string tenantId, string previewId, CancellationToken cancellationToken = default)
            {
                _items.Remove(previewId);
                return Task.CompletedTask;
            }
        }
    }
}
