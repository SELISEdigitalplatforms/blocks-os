using System.Text.Json;
using Blocks.Notifications;
using Data.Worker.Consumers.DataImport;
using DataGateway.DomainService.Models.Events;
using DataGateway.Rest.Import;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Workers.Tests.DataHost;

/// <summary>
/// The data import consumer (spec #385 §6.3 step 9, §6.4): exactly one <c>data-import</c> notification per delivery,
/// to the caller, whatever the job did; the payload as the console reads it (C12-C14, C17).
/// </summary>
public sealed class DataImportEventConsumerTests
{
    private readonly Mock<IDataImportJob> _job = new();
    private readonly Mock<IBuiltInNotificationSender> _sender = new();
    private readonly List<BuiltInPayloadNotification> _sent = [];

    public DataImportEventConsumerTests()
    {
        _sender.Setup(s => s.SendAsync(It.IsAny<BuiltInPayloadNotification>()))
            .Callback<BuiltInPayloadNotification>(_sent.Add).ReturnsAsync(true);
    }

    private DataImportEventConsumer Consumer() => new(_job.Object, _sender.Object, NullLogger<DataImportEventConsumer>.Instance);

    private static DataImportEvent Event() => new()
    {
        FileId = "f-1",
        ProjectKey = "project-1",
        SchemaName = "Product",
        MessageCoRelationId = "c-1",
        CallerUserId = "u1",
        CallerTenantId = "root-tenant",
        CallerOrganizationId = "org-1",
    };

    private void JobEnds(DataImportOutcome outcome) =>
        _job.Setup(j => j.RunAsync(It.IsAny<DataImportEvent>(), It.IsAny<CancellationToken>())).ReturnsAsync(outcome);

    /// <summary>The payload as the console receives it: <c>denormalizedPayload</c> is the serialised object.</summary>
    private static JsonElement Received(BuiltInPayloadNotification notification)
    {
        var denormalizedPayload = JsonSerializer.Serialize(notification.Payload);
        using var document = JsonDocument.Parse(denormalizedPayload);
        return document.RootElement.Clone();
    }

    private static DataImportError Error(int record, string message = "Field 'Name' is required.") =>
        new(record, "Name", message, "Required");

    [Fact]
    public async Task Success_sends_one_notification_to_the_caller_with_the_payload_the_console_reads_H3_H8()
    {
        JobEnds(DataImportOutcome.Success(2));

        await Consumer().Consume(Event());

        var sent = _sent.Should().ContainSingle().Subject;
        sent.ConfigurationName.Should().Be("data-import");
        sent.TenantId.Should().Be("root-tenant");
        sent.UserIds.Should().Equal("u1");
        sent.OrganizationId.Should().Be("org-1");
        sent.ResponseKey.Should().Be("c-1");
        sent.ResponseValue.Should().Be("True");

        var payload = Received(sent);
        payload.EnumerateObject().Select(p => p.Name).Should().Equal(
            "IsSuccess", "SchemaName", "FileId", "CorrelationId", "ImportedCount", "SkippedCount", "ErrorCode", "TotalErrorCount", "Errors",
            "title", "description");
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        payload.GetProperty("SchemaName").GetString().Should().Be("Product");
        payload.GetProperty("FileId").GetString().Should().Be("f-1");
        payload.GetProperty("CorrelationId").GetString().Should().Be("c-1");
        payload.GetProperty("ImportedCount").GetInt32().Should().Be(2);
        payload.GetProperty("ErrorCode").ValueKind.Should().Be(JsonValueKind.Null);
        payload.GetProperty("TotalErrorCount").GetInt32().Should().Be(0);
        payload.GetProperty("Errors").GetArrayLength().Should().Be(0);
        payload.GetProperty("title").GetString().Should().Be("Data import finished");
        payload.GetProperty("description").GetString().Should().Be("2 records imported into Product.");
    }

    [Fact]
    public async Task Success_of_an_export_file_counts_the_skipped_records()
    {
        JobEnds(DataImportOutcome.Success(20, skippedCount: 100));

        await Consumer().Consume(Event());

        var payload = Received(_sent.Single());
        payload.GetProperty("ImportedCount").GetInt32().Should().Be(20);
        payload.GetProperty("SkippedCount").GetInt32().Should().Be(100);
        payload.GetProperty("description").GetString().Should()
            .Be("20 records imported into Product. 100 already existed and were skipped.");
    }

    [Fact]
    public async Task Validation_failure_lists_the_first_50_errors_in_record_order_and_counts_them_all_C13()
    {
        JobEnds(DataImportOutcome.Invalid([.. Enumerable.Range(1, 60).Reverse().Select(i => Error(i))]));

        await Consumer().Consume(Event());

        var payload = Received(_sent.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        payload.GetProperty("ErrorCode").GetString().Should().Be("VALIDATION_FAILED");
        payload.GetProperty("ImportedCount").GetInt32().Should().Be(0);
        payload.GetProperty("TotalErrorCount").GetInt32().Should().Be(60);
        var errors = payload.GetProperty("Errors").EnumerateArray().ToList();
        errors.Should().HaveCount(50);
        errors.Select(e => e.GetProperty("Record").GetInt32()).Should().Equal(Enumerable.Range(1, 50));
        errors[0].EnumerateObject().Select(p => p.Name).Should().Equal("Record", "Field", "Message", "ValidationType");
        payload.GetProperty("title").GetString().Should().Be("Data import failed");
        payload.GetProperty("description").GetString().Should().Be("Nothing was imported into Product.");
        _sent.Single().ResponseValue.Should().Be("False");
    }

    [Fact]
    public async Task An_error_that_cannot_be_named_comes_last_with_a_null_record()
    {
        JobEnds(DataImportOutcome.Invalid([new DataImportError(null, "Name", "Duplicate.", "Unique"), Error(3)]));

        await Consumer().Consume(Event());

        var errors = Received(_sent.Single()).GetProperty("Errors").EnumerateArray().ToList();
        errors[0].GetProperty("Record").GetInt32().Should().Be(3);
        errors[1].GetProperty("Record").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_message_is_cut_at_300_characters_C14()
    {
        JobEnds(DataImportOutcome.Invalid([Error(1, new string('m', 301)), Error(2, new string('n', 300))]));

        await Consumer().Consume(Event());

        var errors = Received(_sent.Single()).GetProperty("Errors").EnumerateArray().ToList();
        errors[0].GetProperty("Message").GetString().Should().Be(new string('m', 300));
        errors[1].GetProperty("Message").GetString().Should().Be(new string('n', 300));
    }

    [Theory]
    [InlineData("INVALID_FILE")]
    [InlineData("FILE_NOT_FOUND")]
    [InlineData("ATOMIC_NOT_SUPPORTED")]
    [InlineData("TRANSACTION_OUTCOME_UNKNOWN")]
    public async Task A_job_level_failure_sends_its_code_and_no_errors(string code)
    {
        JobEnds(DataImportOutcome.Failed(code));

        await Consumer().Consume(Event());

        var payload = Received(_sent.Single());
        payload.GetProperty("ErrorCode").GetString().Should().Be(code);
        payload.GetProperty("TotalErrorCount").GetInt32().Should().Be(0);
        payload.GetProperty("Errors").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_job_that_throws_still_sends_one_IMPORT_FAILED_notification_and_the_consumer_does_not_throw()
    {
        _job.Setup(j => j.RunAsync(It.IsAny<DataImportEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("value E2E-SECRET-1 broke it"));

        await Consumer().Invoking(c => c.Consume(Event())).Should().NotThrowAsync();

        var payload = Received(_sent.Should().ContainSingle().Subject);
        payload.GetProperty("ErrorCode").GetString().Should().Be("IMPORT_FAILED");
        payload.GetRawText().Should().NotContain("E2E-SECRET-1");
    }

    [Fact]
    public async Task A_redelivered_message_runs_the_import_again_and_notifies_again_C17()
    {
        JobEnds(DataImportOutcome.Success(1));

        await Consumer().Consume(Event());
        await Consumer().Consume(Event());

        _job.Verify(j => j.RunAsync(It.IsAny<DataImportEvent>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _sent.Should().HaveCount(2);
    }

    [Fact]
    public void A_cut_never_ends_in_half_a_surrogate_pair()
    {
        var message = new string('a', 299) + "\U0001F600" + "tail";

        DataImportNotification.Cut(message).Should().Be(new string('a', 299));
    }
}
