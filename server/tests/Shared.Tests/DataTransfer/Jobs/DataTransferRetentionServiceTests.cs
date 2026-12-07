using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static Shared.Tests.DataTransfer.Jobs.JobTestSupport;

namespace Shared.Tests.DataTransfer.Jobs;

public sealed class DataTransferRetentionServiceTests : IDisposable
{
    private readonly FakeJobStore _store = new();
    private readonly Mock<ITransferFileStore> _files = new();
    private readonly Mock<ITenants> _tenants = new();
    private readonly List<string> _deleted = [];
    private readonly ServiceProvider _provider;

    public DataTransferRetentionServiceTests()
    {
        _files.Setup(f => f.DeleteAsync(It.IsAny<string>())).Callback<string>(_deleted.Add).ReturnsAsync(true);
        _tenants.Setup(t => t.GetTenantDatabaseConnectionStrings())
            .Returns(new Dictionary<string, (string, string)> { [TenantKey] = ("db", "cs") });
        _provider = new ServiceCollection()
            .AddSingleton<IDataTransferJobStore>(_store)
            .AddSingleton(_files.Object)
            .BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        BlocksContext.ClearContext();
    }

    private DataTransferRetentionService Sut() => new(
        _provider.GetRequiredService<IServiceScopeFactory>(), _tenants.Object, Time(), NullLogger<DataTransferRetentionService>.Instance);

    [Fact]
    public async Task Past_exports_expire_whatever_their_status_and_their_files_are_deleted()
    {
        _store.Rows["ready"] = Export("ready", expiresAt: Now.AddMinutes(-1));
        _store.Rows["failed"] = Export("failed", TransferStatuses.Failed, expiresAt: Now.AddDays(-1), fileId: null);
        _store.Rows["stuck"] = Export("stuck", TransferStatuses.Running, expiresAt: Now.AddDays(-2), fileId: null);
        _store.Rows["fresh"] = Export("fresh", expiresAt: Now.AddMinutes(1), fileId: "file-2");
        _store.Rows["failed"].ReasonCode = "INTERNAL_ERROR";

        await Sut().RunOnceAsync(default);

        _store.Rows["ready"].Status.Should().Be(TransferStatuses.Expired);
        _store.Rows["ready"].FileId.Should().BeNull();
        _store.Rows["ready"].ExpiredAt.Should().Be(Now);
        _store.Rows["failed"].Status.Should().Be(TransferStatuses.Expired);
        _store.Rows["failed"].ReasonCode.Should().Be("INTERNAL_ERROR", "the reason is kept");
        _store.Rows["stuck"].Status.Should().Be(TransferStatuses.Expired);
        _store.Rows["fresh"].Status.Should().Be(TransferStatuses.Ready);
        _deleted.Should().Equal("file-1");
        _store.Rows.Should().ContainKey("ready", "expired export rows are kept");
    }

    [Fact]
    public async Task A_failed_delete_keeps_the_file_id_and_the_next_run_retries()
    {
        _store.Rows["ready"] = Export("ready", expiresAt: Now.AddMinutes(-1));
        _files.SetupSequence(f => f.DeleteAsync("file-1")).ReturnsAsync(false).ThrowsAsync(new TimeoutException()).ReturnsAsync(true);

        await Sut().RunOnceAsync(default);
        _store.Rows["ready"].Status.Should().Be(TransferStatuses.Expired);
        _store.Rows["ready"].FileId.Should().Be("file-1");

        await Sut().RunOnceAsync(default);
        _store.Rows["ready"].FileId.Should().Be("file-1");

        await Sut().RunOnceAsync(default);
        _store.Rows["ready"].FileId.Should().BeNull();

        _store.Saves.Clear();
        await Sut().RunOnceAsync(default);
        _store.Saves.Should().BeEmpty("a run after everything is cleaned changes nothing");
    }

    [Fact]
    public async Task Imports_older_than_seven_days_are_removed_whatever_their_status()
    {
        _store.Rows["old"] = Import("old", TransferStatuses.Done, createdAt: Now.AddDays(-7));
        _store.Rows["old-running"] = Import("old-running", TransferStatuses.Running, createdAt: Now.AddDays(-8));
        _store.Rows["recent"] = Import("recent", TransferStatuses.Done, createdAt: Now.AddDays(-6));

        await Sut().RunOnceAsync(default);

        _store.Rows.Keys.Should().BeEquivalentTo("recent");
    }

    [Fact]
    public async Task One_tenants_failure_does_not_stop_the_others_and_each_runs_in_a_no_user_context()
    {
        _tenants.Setup(t => t.GetTenantDatabaseConnectionStrings())
            .Returns(new Dictionary<string, (string, string)> { ["broken"] = ("db", "cs"), [TenantKey] = ("db", "cs") });
        _store.Rows["ready"] = Export("ready", expiresAt: Now.AddMinutes(-1));
        _store.Rows["broken-job"] = Export("broken-job", expiresAt: Now.AddMinutes(-1), fileId: "boom", tenant: "broken");
        _files.Setup(f => f.DeleteAsync("boom")).Returns(() =>
        {
            BlocksContext.GetContext()!.UserId.Should().BeEmpty();
            return Task.FromException<bool>(new OperationCanceledException("not a host stop"));
        });

        await Sut().RunOnceAsync(default);

        _store.Rows["ready"].Status.Should().Be(TransferStatuses.Expired);
        _store.Rows["ready"].FileId.Should().BeNull();
    }
}
