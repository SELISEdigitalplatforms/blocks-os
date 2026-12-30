using System.Diagnostics;
using System.Text;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Import;
using FluentAssertions;
using Moq;
using Xunit.Abstractions;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest.Import;

/// <summary>Runs only when BLOCKS_PERF_TESTS=1 (as <c>Logic.TestSupport.PerformanceFactAttribute</c>), so CI never asserts timings.</summary>
public sealed class DataImportPerformanceFactAttribute : FactAttribute
{
    public DataImportPerformanceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BLOCKS_PERF_TESTS") != "1")
            Skip = "Performance harness; set BLOCKS_PERF_TESTS=1 and run in Release.";
    }
}

/// <summary>
/// The D24 budgets (spec #385 §5), opt-in: P-a the endpoint's p95 whatever the file size, P-b a valid 1000-record /
/// about 10 MB file imported and an all-invalid one reported, P-c the managed-heap growth of one job. Each run
/// three times on a one-node replica set; every value is written to the test output.
/// </summary>
[Collection("MongoReplicaSet")]
public sealed class DataImportBenchmarkTests(MongoReplicaSetFixture fixture, ITestOutputHelper output) : IDisposable
{
    private const int Records = 1000;
    private const int Runs = 3;

    public void Dispose() => ClearContext();

    /// <summary>10 scalar fields in all (Name unique, ParentId a reference rule) and a text field that makes the file about 10 MB.</summary>
    private static List<FieldDefinitionResponse> ExtraFields() =>
        [Field("Text"), Field("Code"), Field("Color"), Field("Size", "Int"), Field("Weight", "Float"), Field("Active", "Boolean")];

    private static string File(bool valid)
    {
        var text = new string('x', 10_200);
        var builder = new StringBuilder("[");
        for (var i = 0; i < Records; i++)
        {
            if (i > 0)
                builder.Append(',');
            var name = valid ? $"\"Name\":\"product-{i}\"," : $"\"Name\":{i},";
            builder.Append($$"""{{{name}}"Price":{{i}},"ParentId":"p-0","Text":"{{text}}","Code":"c{{i}}","Color":"blue","Size":{{i % 50}},"Weight":1.5,"Active":true}""");
        }
        builder.Append(']');
        return builder.ToString().Replace("{\"Name\":\"product-0\"", "{\"ItemId\":\"p-0\",\"Name\":\"product-0\"", StringComparison.Ordinal);
    }

    [DataImportPerformanceFact]
    public async Task P_b_and_P_c_valid_and_all_invalid_files_meet_the_budgets()
    {
        var valid = File(valid: true);
        var invalid = File(valid: false);
        output.WriteLine($"Machine: {Environment.ProcessorCount} logical CPUs, {Environment.OSVersion}, .NET {Environment.Version}; valid file {Encoding.UTF8.GetByteCount(valid):N0} bytes");

        for (var run = 1; run <= Runs; run++)
        {
            var bed = new DataImportJobBed(fixture.CreateDatabase(), extraFields: ExtraFields());
            bed.Serve(valid);
            var (outcome, elapsed, heapGrowth) = await MeasureAsync(bed);
            outcome.Should().BeEquivalentTo(DataImportOutcome.Success(Records));
            output.WriteLine($"P-b valid run {run}: {elapsed.TotalSeconds:F2} s; P-c heap growth {heapGrowth / 1048576.0:F1} MB");
            elapsed.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(20));
            heapGrowth.Should().BeLessThanOrEqualTo(200L * 1024 * 1024);

            var invalidBed = new DataImportJobBed(fixture.CreateDatabase(), extraFields: ExtraFields());
            invalidBed.Serve(invalid);
            var (failed, invalidElapsed, invalidGrowth) = await MeasureAsync(invalidBed);
            failed.ErrorCode.Should().Be("VALIDATION_FAILED");
            failed.Errors.Count.Should().BeGreaterThanOrEqualTo(Records);
            output.WriteLine($"P-b all-invalid run {run}: {invalidElapsed.TotalSeconds:F2} s; P-c heap growth {invalidGrowth / 1048576.0:F1} MB");
            invalidElapsed.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(10));
            invalidGrowth.Should().BeLessThanOrEqualTo(200L * 1024 * 1024);
        }
    }

    /// <summary>The job from consume to the notification payload built, and the peak managed heap above the value before it.</summary>
    private static async Task<(DataImportOutcome Outcome, TimeSpan Elapsed, long HeapGrowth)> MeasureAsync(DataImportJobBed bed)
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var peak = before;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                peak = Math.Max(peak, GC.GetTotalMemory(false));
                await Task.Delay(5);
            }
        });

        var watch = Stopwatch.StartNew();
        var outcome = await bed.RunAsync();
        _ = System.Text.Json.JsonSerializer.Serialize(DataImportNotification.Payload(DataImportJobBed.Event(), outcome));
        watch.Stop();
        await stop.CancelAsync();
        await sampler;
        peak = Math.Max(peak, GC.GetTotalMemory(false));
        return (outcome, watch.Elapsed, peak - before);
    }

    [DataImportPerformanceFact]
    public async Task P_a_the_endpoint_p95_is_within_300_ms_for_a_1_KB_and_a_10_MB_file()
    {
        var bed = new DataImportJobBed(fixture.CreateDatabase());
        var models = new Mock<IEntityModelProvider>();
        models.Setup(m => m.GetAsync(Rest.BatchTestSupport.Tenant, "Product")).ReturnsAsync(bed.Product);
        var files = new Mock<IDataImportFileReader>();
        files.Setup(f => f.CheckAsync("small")).ReturnsAsync(1024);
        files.Setup(f => f.CheckAsync("large")).ReturnsAsync(10_485_760);
        var messages = new Mock<IMessageClient>();
        var service = new DataImportRequestService(models.Object, files.Object, bed.Tx.Transactions, messages.Object,
            new ErrorRecordingLogger<DataImportRequestService>());

        for (var run = 1; run <= Runs; run++)
        {
            foreach (var fileId in new[] { "small", "large" })
            {
                var times = new List<double>();
                for (var call = 0; call < 55; call++)
                {
                    var http = Rest.BatchTestSupport.Request();
                    SetContext(userId: "u1", tenantId: Rest.BatchTestSupport.Tenant, impersonated: true);
                    var watch = Stopwatch.StartNew();
                    var response = await service.QueueAsync(http,
                        new ImportDataRequest { SchemaName = "Product", FileId = fileId, MessageCoRelationId = "c-" + call }, CancellationToken.None);
                    watch.Stop();
                    response.HttpStatusCode.Should().Be(200);
                    if (call >= 5)
                        times.Add(watch.Elapsed.TotalMilliseconds);
                }
                times.Sort();
                var p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
                output.WriteLine($"P-a run {run} {fileId}: p95 {p95:F1} ms (50 calls after 5 warm-up)");
                p95.Should().BeLessThanOrEqualTo(300);
            }
        }
    }
}
