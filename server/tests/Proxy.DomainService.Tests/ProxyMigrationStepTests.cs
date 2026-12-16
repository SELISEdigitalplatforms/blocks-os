using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Migration;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Proxy.DomainService.Dtos;
using Blocks.Genesis.Entities.Logic;
using Proxy.DomainService.Repositories;
using Proxy.DomainService.Services;
using Proxy.DomainService.Transfer;
using Proxy.DomainService.Utils;

namespace Proxy.DomainService.Tests
{
    /// <summary>
    /// The proxies step of an environment migration: export in the source, preview and apply in the target through
    /// <see cref="IProxyTransferService"/>, each environment its own provider and mocks.
    /// </summary>
    public class ProxyMigrationStepTests
    {
        private const string Source = "source";
        private const string Target = "target";

        private readonly Mock<IProxyRepository> _sourceRepo = new();
        private readonly Mock<IProxyTransferService> _sourceTransfer = new();
        private readonly Mock<IProxyRepository> _targetRepo = new();
        private readonly Mock<IProxyTransferService> _targetTransfer = new();
        private readonly ProxyMigrationStep _step;

        public ProxyMigrationStepTests()
        {
            var places = new FakePlaces(new Dictionary<string, IServiceProvider>
            {
                [Source] = Provider(_sourceRepo, _sourceTransfer),
                [Target] = Provider(_targetRepo, _targetTransfer),
            });
            _step = new ProxyMigrationStep(places);

            // The source has four proxies; the target sees one new, one changed, one same and one blocked.
            Given("new", ProxyTransferService.StatusNew);
            Given("changed", ProxyTransferService.StatusChanged, version: 4);
            Given("same", ProxyTransferService.StatusSame);
            Given("blocked", ProxyTransferService.StatusBlocked, reasonCode: "slugConflict");
            _sourceRepo.Setup(r => r.GetAllAsync(Source, null, null, ProxyMigrationStep.PageSize, 0))
                .ReturnsAsync(new[] { "new", "changed", "same", "blocked" }.Select(id => new ProxyDetailEntity { ItemId = id, TenantId = Source, Name = id, Slug = id, Upstream = "https://example.com" }).ToList());
            _targetTransfer.Setup(t => t.ApplyAsync(Target, It.IsAny<ProxyImportApplyRequestDto>()))
                .ReturnsAsync((string _, ProxyImportApplyRequestDto r) => ProxyTransferResponse<ProxyImportResultDto>.Ok(
                    new ProxyImportResultDto { ItemId = r.File!.Proxy!["itemId"]!.GetValue<string>(), Applied = true }));
        }

        private static ServiceProvider Provider(Mock<IProxyRepository> repo, Mock<IProxyTransferService> transfer) =>
            new ServiceCollection().AddSingleton(repo.Object).AddSingleton(transfer.Object).BuildServiceProvider();

        private void Given(string id, string status, int? version = null, string? reasonCode = null)
        {
            var file = new ProxyExportFile { Proxy = new JsonObject { ["itemId"] = id, ["name"] = id } };
            _sourceTransfer.Setup(t => t.ExportAsync(Source, id)).ReturnsAsync(ProxyTransferResponse<ProxyExportFile>.Ok(file));
            _targetTransfer.Setup(t => t.PreviewAsync(Target, file)).ReturnsAsync(ProxyTransferResponse<ProxyImportResultDto>.Ok(
                new ProxyImportResultDto { ItemId = id, Status = status, CurrentVersion = version, ReasonCode = reasonCode }));
        }

        private static TransferMigrationRun Run(bool updateExisting) => new(Source, Target, updateExisting, CopySecrets: false, JobId: "job-1");

        [Fact]
        public async Task Review_CountsNewChangedSameAndBlocked_UpdateOff()
        {
            var review = await _step.ReviewAsync(Run(updateExisting: false), CancellationToken.None);

            review.Area.Should().Be("proxies");
            review.Should().BeEquivalentTo(new { New = 1, Update = 0, Unchanged = 2, Blocked = 1 });
            review.Issues.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Name = "blocked", Code = DataTransferCodes.SameNameExists });
            _targetTransfer.Verify(t => t.ApplyAsync(It.IsAny<string>(), It.IsAny<ProxyImportApplyRequestDto>()), Times.Never);
        }

        [Fact]
        public async Task Review_CountsChangedAsUpdate_UpdateOn()
        {
            var review = await _step.ReviewAsync(Run(updateExisting: true), CancellationToken.None);

            review.Should().BeEquivalentTo(new { New = 1, Update = 1, Unchanged = 1, Blocked = 1 });
        }

        [Fact]
        public async Task Apply_CreatesNew_UpdatesChangedWithTakeIncoming_LeavesTheRest()
        {
            var result = await _step.ApplyAsync(Run(updateExisting: true), CancellationToken.None);

            result.Should().BeEquivalentTo(new { Format = "proxies", Created = 1, Updated = 1, Skipped = 2, Failed = 0 });
            result.Rows.Select(r => (r.Key, r.Outcome, r.ReasonCode)).Should().Equal(
                ("new", ImportResultRow.OutcomeCreated, null),
                ("changed", ImportResultRow.OutcomeUpdated, null),
                ("same", ImportResultRow.OutcomeSkipped, DataTransferCodes.SkippedByUser),
                ("blocked", ImportResultRow.OutcomeSkipped, DataTransferCodes.SameNameExists));
            _targetTransfer.Verify(t => t.ApplyAsync(Target, It.Is<ProxyImportApplyRequestDto>(r =>
                r.File!.Proxy!["itemId"]!.GetValue<string>() == "changed" && r.Resolution == ProxyTransferService.TakeIncoming && r.ExpectedVersion == 4)), Times.Once);
            _targetTransfer.Verify(t => t.ApplyAsync(Target, It.IsAny<ProxyImportApplyRequestDto>()), Times.Exactly(2));
            _targetRepo.Verify(r => r.DeleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task Apply_UpdateOff_LeavesChangedAsItIs()
        {
            var result = await _step.ApplyAsync(Run(updateExisting: false), CancellationToken.None);

            result.Should().BeEquivalentTo(new { Created = 1, Updated = 0, Skipped = 3 });
            _targetTransfer.Verify(t => t.ApplyAsync(Target, It.IsAny<ProxyImportApplyRequestDto>()), Times.Once);
        }

        [Fact]
        public async Task Apply_VersionConflict_IsAFailedRow()
        {
            _targetTransfer.Setup(t => t.ApplyAsync(Target, It.Is<ProxyImportApplyRequestDto>(r => r.Resolution == ProxyTransferService.TakeIncoming && r.ExpectedVersion == 4)))
                .ReturnsAsync(ProxyTransferResponse<ProxyImportResultDto>.Fail(409, ProxyErrorCodes.VersionConflict, "changed"));

            var result = await _step.ApplyAsync(Run(updateExisting: true), CancellationToken.None);

            result.Rows.Single(r => r.Key == "changed").Should().BeEquivalentTo(new { Outcome = ImportResultRow.OutcomeFailed, ReasonCode = DataTransferCodes.TargetChanged });
        }

        /// <summary>Runs the work with the provider of the named environment.</summary>
        private sealed class FakePlaces(Dictionary<string, IServiceProvider> providers) : ITransferMigrationPlaces
        {
            public Task<T> InAsync<T>(string tenantId, Func<IServiceProvider, Task<T>> work) => work(providers[tenantId]);
        }
    }
}
