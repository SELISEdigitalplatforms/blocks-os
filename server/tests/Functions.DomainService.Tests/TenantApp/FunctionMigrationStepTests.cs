using Blocks.DataTransfer;
using ImportPreview = Functions.DomainService.TenantApp.Transfer.ImportPreview;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Migration;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The <c>functions</c> migration step over the project export and import: the live export of the source, the import
    /// review in the target (counted, then dropped), and an apply whose choices come from the switches, never removing
    /// files only in the target.
    /// </summary>
    public sealed class FunctionMigrationStepTests : IDisposable
    {
        private const string Source = "source-1";
        private const string Target = "target-1";
        private const string User = "user-1";
        private const string Orders = "functions/orders.ts";
        private const string Refund = "functions/refund.ts";
        private const string Price = "lib/price.ts";
        private const string Old = "functions/old.ts";

        private readonly Mock<IFunctionExportService> _export = new();
        private readonly Mock<IFunctionImportService> _import = new();
        private readonly Mock<IFunctionImportApplyService> _apply = new();
        private readonly Mock<IImportPreviewRepository> _previews = new();
        private readonly ServiceProvider _provider;
        private readonly List<string> _tenants = [];
        private ImportApplyRequest? _request;

        public FunctionMigrationStepTests()
        {
            BlocksContext.SetContext(BlocksContext.Create(
                tenantId: "console-1", roles: [], userId: User, isAuthenticated: true, requestUri: "https://console.blocks.com/test",
                organizationId: "org-1", expireOn: DateTime.UtcNow.AddHours(1), email: "a@b.c", permissions: [], userName: "a",
                phoneNumber: "0", displayName: "A", oauthToken: string.Empty, originalTenantId: "console-1"));

            var zip = TransferZip.Write(
                new Dictionary<string, string>
                {
                    [Orders] = "export default 1;\n",
                    [Refund] = "export default 2;\n",
                    [Price] = "export const p = 1;\n",
                    ["package.json"] = """{ "dependencies": { "zod": "3.0.0", "lodash": "4.17.21" } }""",
                },
                null,
                new TransferManifest(TransferZip.Format, "Shop", TransferVersions.Live, 3, "c1", DateTime.UtcNow, [], []));
            _export.Setup(e => e.ExportAsync(Source, User, TransferVersions.Live, It.IsAny<CancellationToken>()))
                .Callback(() => _tenants.Add("export:" + BlocksContext.GetContext()!.TenantId))
                .ReturnsAsync(new ExportFile("shop-live-v3.zip", zip));
            Preview(
                [
                    new ImportFileEntry(Orders, ImportFileStatus.New, false, 1, 0),
                    new ImportFileEntry(Refund, ImportFileStatus.Changed, true, 1, 1),
                    new ImportFileEntry(Old, ImportFileStatus.OnlyHere, false, 0, 0),
                ],
                [
                    new ImportPackageEntry("zod", ImportPackageKind.Add, null, "3.0.0"),
                    new ImportPackageEntry("lodash", ImportPackageKind.Update, "4.17.20", "4.17.21"),
                ]);
            _apply.Setup(a => a.ApplyAsync(Target, User, "p1", It.IsAny<ImportApplyRequest>(), It.IsAny<CancellationToken>()))
                .Callback((string _, string _, string _, ImportApplyRequest request, CancellationToken _) => _request = request)
                .ReturnsAsync(new ImportApplyResult(2, 1, 1, 0, 1, [], [], 0));

            var services = new ServiceCollection();
            services.AddSingleton(_export.Object);
            services.AddSingleton(_import.Object);
            services.AddSingleton(_apply.Object);
            services.AddSingleton(_previews.Object);
            services.AddSingleton<ITransferMigrationPlaces, TransferMigrationPlaces>();
            services.AddFunctionMigration();
            _provider = services.BuildServiceProvider();
        }

        public void Dispose()
        {
            _provider.Dispose();
            BlocksContext.ClearContext();
        }

        private void Preview(IReadOnlyList<ImportFileEntry> files, IReadOnlyList<ImportPackageEntry> packages) =>
            _import.Setup(i => i.PreviewZipAsync(Target, User, It.IsAny<Stream>(), It.IsAny<long>(), null, It.IsAny<CancellationToken>()))
                .Callback(() => _tenants.Add("preview:" + BlocksContext.GetContext()!.TenantId))
                .ReturnsAsync(new ImportPreview("p1", DateTime.UtcNow.AddMinutes(30), new ImportSourceView("zip", "Shop", "Shop", "v3", null, 4),
                    "Target", null, 1, files, packages, [], []));

        private ITransferMigrationStep Step()
        {
            using var scope = _provider.CreateScope();
            return scope.ServiceProvider.GetServices<ITransferMigrationStep>().Single(s => s.Area == "functions");
        }

        private static TransferMigrationRun Run(bool updateExisting) => new(Source, Target, updateExisting, CopySecrets: false, JobId: "job-1");

        [Fact]
        public void Step_IsFunctions_OnTheLogicJobQueue()
        {
            Step().Area.Should().Be("functions");
            Step().Queue.Should().Be(DataTransferQueues.Jobs);
        }

        [Theory]
        [InlineData(false, 0, 3)]
        [InlineData(true, 2, 1)]
        public async Task Review_CountsFilesAndPackages_AndDropsTheReview(bool updateExisting, int expectedUpdate, int expectedUnchanged)
        {
            var review = await Step().ReviewAsync(Run(updateExisting), CancellationToken.None);

            // New: orders.ts and zod. Changed: refund.ts and lodash. Same: lib/price.ts. Only in the target: not counted.
            review.Area.Should().Be("functions");
            review.New.Should().Be(2);
            review.Update.Should().Be(expectedUpdate);
            review.Unchanged.Should().Be(expectedUnchanged);
            _tenants.Should().Equal("export:" + Source, "preview:" + Target);
            _previews.Verify(p => p.DeleteAsync(Target, "p1", It.IsAny<CancellationToken>()), Times.Once);
            _apply.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Apply_WithUpdate_TakesNewAndChanged_ConflictsAsIncoming_NeverRemoves()
        {
            var result = await Step().ApplyAsync(Run(updateExisting: true), CancellationToken.None);

            _request.Should().NotBeNull();
            _request!.RemoveOnlyHere.Should().BeFalse();
            _request.Files.Should().BeEquivalentTo([
                new ImportFileChoice(Orders, true),
                new ImportFileChoice(Refund, true, ImportResolution.Incoming)]);
            _request.Packages.Should().BeEquivalentTo([new ImportPackageChoice("zod", true), new ImportPackageChoice("lodash", true)]);
            result.Format.Should().Be("functions");
            result.Created.Should().Be(2);
            result.Updated.Should().Be(2);
            result.Skipped.Should().Be(0);
            result.Rows.Select(r => r.Key).Should().NotContain(Old);
        }

        [Fact]
        public async Task Apply_WithoutUpdate_TakesOnlyNew_KeepsTheTargetsChanges()
        {
            var result = await Step().ApplyAsync(Run(updateExisting: false), CancellationToken.None);

            _request!.Files.Should().BeEquivalentTo([
                new ImportFileChoice(Orders, true),
                new ImportFileChoice(Refund, false, ImportResolution.Mine)]);
            _request.Packages.Should().BeEquivalentTo([new ImportPackageChoice("zod", true), new ImportPackageChoice("lodash", false)]);
            result.Created.Should().Be(2);
            result.Updated.Should().Be(0);
            result.Skipped.Should().Be(2);
        }

        [Fact]
        public async Task Apply_NothingToTake_DoesNotApply_AndDropsTheReview()
        {
            Preview([new ImportFileEntry(Refund, ImportFileStatus.Changed, false, 1, 1)], []);

            var result = await Step().ApplyAsync(Run(updateExisting: false), CancellationToken.None);

            result.Skipped.Should().Be(1);
            _apply.VerifyNoOtherCalls();
            _previews.Verify(p => p.DeleteAsync(Target, "p1", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task NothingLiveInTheSource_MovesNothing()
        {
            _export.Setup(e => e.ExportAsync(Source, User, TransferVersions.Live, It.IsAny<CancellationToken>()))
                .ThrowsAsync(FunctionAppException.NotFound("Nothing is live yet."));

            var review = await Step().ReviewAsync(Run(updateExisting: true), CancellationToken.None);
            var result = await Step().ApplyAsync(Run(updateExisting: true), CancellationToken.None);

            (review.New + review.Update + review.Unchanged).Should().Be(0);
            result.Rows.Should().BeEmpty();
            _import.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task AFunctionsRefusal_IsTheStepsReasonCode()
        {
            _import.Setup(i => i.PreviewZipAsync(Target, User, It.IsAny<Stream>(), It.IsAny<long>(), null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(FunctionAppException.Conflict("Resolve the merge first."));

            var act = () => Step().ApplyAsync(Run(updateExisting: true), CancellationToken.None);

            (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(FunctionAppCodes.Conflict);
        }
    }
}
