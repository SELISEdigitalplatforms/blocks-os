using Blocks.Genesis;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Import;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Moq;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest.Import;

/// <summary>
/// A standalone MongoDB (no transactions, D26; this replaces the dev E2E step): the endpoint answers 501
/// <c>ATOMIC_NOT_SUPPORTED</c> with the §6.1 text and queues nothing, and the job run against it ends
/// <c>ATOMIC_NOT_SUPPORTED</c> with nothing written (C2).
/// </summary>
[Collection("Mongo")]
public sealed class DataImportStandaloneTests(MongoFixture fixture) : IDisposable
{
    public void Dispose() => ClearContext();

    [Fact]
    public async Task The_endpoint_answers_501_and_queues_nothing_C2()
    {
        var bed = new DataImportJobBed(fixture.CreateDatabase());
        var models = new Mock<IEntityModelProvider>();
        models.Setup(m => m.GetAsync(BatchTestSupport.Tenant, "Product")).ReturnsAsync(bed.Product);
        var files = new Mock<IDataImportFileReader>();
        files.Setup(f => f.CheckAsync("file-1")).ReturnsAsync(20);
        var messages = new Mock<IMessageClient>();
        var service = new DataImportRequestService(models.Object, files.Object, bed.Tx.Transactions, messages.Object,
            new ErrorRecordingLogger<DataImportRequestService>());
        var http = Request();
        SetContext(userId: "u1", tenantId: BatchTestSupport.Tenant, impersonated: true);

        var response = await service.QueueAsync(http,
            new ImportDataRequest { SchemaName = "Product", FileId = "file-1", MessageCoRelationId = "c-1" }, CancellationToken.None);

        response.HttpStatusCode.Should().Be(StatusCodes.Status501NotImplemented);
        response.Message.Should().Be("ATOMIC_NOT_SUPPORTED");
        response.Data!.Message.Should().Be(DataImportCodes.AtomicNotSupportedMessage);
        messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DataImportEvent>>()), Times.Never);
    }

    [Fact]
    public async Task The_job_ends_ATOMIC_NOT_SUPPORTED_with_nothing_written_C2()
    {
        var bed = new DataImportJobBed(fixture.CreateDatabase());
        bed.Serve("""[{"Name":"A"},{"Name":"B"}]""");

        var outcome = await bed.RunAsync();

        outcome.Should().BeEquivalentTo(DataImportOutcome.Failed("ATOMIC_NOT_SUPPORTED"));
        bed.Count().Should().Be(0);
        bed.Tx.Queue.Items.Should().BeEmpty();
    }
}
