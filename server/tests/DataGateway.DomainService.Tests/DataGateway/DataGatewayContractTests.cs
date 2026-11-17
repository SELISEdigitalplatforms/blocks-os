using MongoDB.Bson;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using FluentAssertions;
using HotChocolate;

namespace DataGateway.DomainService.Tests;

/// <summary>
/// Contract tests for the model shapes the gateway serialises across a boundary: the GraphQL filter
/// inputs (where an omitted field must stay omitted rather than defaulting), the pipeline and
/// instance records the deployment worker writes, the data change event payload, and the pagination
/// maths on the query response.
/// </summary>
public class DataGatewayContractTests
{
    // ---------------- operation filter inputs ----------------

    [Fact]
    public void StringFilter_LeavesEveryOperatorUnsetUntilItIsAssigned()
    {
        var filter = new StringOperationFilterInput();

        filter.Eq.HasValue.Should().BeFalse();
        filter.Neq.HasValue.Should().BeFalse();
        filter.Contains.HasValue.Should().BeFalse();
        filter.StartsWith.HasValue.Should().BeFalse();
        filter.EndsWith.HasValue.Should().BeFalse();
        filter.In.HasValue.Should().BeFalse();
    }

    [Fact]
    public void StringFilter_DistinguishesAnExplicitNullFromAnOmittedOperator()
    {
        // This is the whole point of Optional<T>: "Eq: null" is a real filter, an absent Eq is not.
        var filter = new StringOperationFilterInput { Eq = new Optional<string?>(null) };

        filter.Eq.HasValue.Should().BeTrue();
        filter.Eq.Value.Should().BeNull();
        filter.Neq.HasValue.Should().BeFalse();
    }

    [Fact]
    public void StringFilter_RoundTripsEveryOperator()
    {
        var filter = new StringOperationFilterInput
        {
            Eq = "a",
            Neq = "b",
            Contains = "c",
            StartsWith = "d",
            EndsWith = "e",
            In = new[] { "f", "g" }
        };

        filter.Eq.Value.Should().Be("a");
        filter.Neq.Value.Should().Be("b");
        filter.Contains.Value.Should().Be("c");
        filter.StartsWith.Value.Should().Be("d");
        filter.EndsWith.Value.Should().Be("e");
        filter.In.Value.Should().BeEquivalentTo(new[] { "f", "g" });
    }

    [Fact]
    public void NumberFilter_RoundTripsEveryOperator()
    {
        var filter = new NumberOperationFilterInput
        {
            Eq = 1.5,
            Neq = 2.5,
            Gt = 3.5,
            Gte = 4.5,
            Lt = 5.5,
            Lte = 6.5,
            In = new[] { 7.5 }
        };

        filter.Eq.Value.Should().Be(1.5);
        filter.Neq.Value.Should().Be(2.5);
        filter.Gt.Value.Should().Be(3.5);
        filter.Gte.Value.Should().Be(4.5);
        filter.Lt.Value.Should().Be(5.5);
        filter.Lte.Value.Should().Be(6.5);
        filter.In.HasValue.Should().BeTrue();
    }

    [Fact]
    public void IntFilter_RoundTripsEveryOperator()
    {
        var filter = new IntOperationFilterInput
        {
            Eq = 1,
            Neq = 2,
            Gt = 3,
            Gte = 4,
            Lt = 5,
            Lte = 6,
            In = new[] { 7 }
        };

        filter.Eq.Value.Should().Be(1);
        filter.Neq.Value.Should().Be(2);
        filter.Gt.Value.Should().Be(3);
        filter.Gte.Value.Should().Be(4);
        filter.Lt.Value.Should().Be(5);
        filter.Lte.Value.Should().Be(6);
        filter.In.HasValue.Should().BeTrue();
    }

    [Fact]
    public void BooleanFilter_OnlySupportsEqualityAndInequality()
    {
        var filter = new BooleanOperationFilterInput { Eq = true, Neq = false };

        filter.Eq.Value.Should().BeTrue();
        filter.Neq.Value.Should().BeFalse();
        typeof(BooleanOperationFilterInput).GetProperty("Gt").Should().BeNull();
        typeof(BooleanOperationFilterInput).GetProperty("In").Should().BeNull();
    }

    [Fact]
    public void DateTimeFilter_RoundTripsEveryOperator()
    {
        var now = new DateTime(2026, 7, 30, 9, 0, 0, DateTimeKind.Utc);
        var filter = new DateTimeOperationFilterInput
        {
            Eq = now,
            Neq = now.AddDays(1),
            Gt = now.AddDays(2),
            Gte = now.AddDays(3),
            Lt = now.AddDays(4),
            Lte = now.AddDays(5),
            In = new[] { now }
        };

        filter.Eq.Value.Should().Be(now);
        filter.Neq.Value.Should().Be(now.AddDays(1));
        filter.Gt.Value.Should().Be(now.AddDays(2));
        filter.Gte.Value.Should().Be(now.AddDays(3));
        filter.Lt.Value.Should().Be(now.AddDays(4));
        filter.Lte.Value.Should().Be(now.AddDays(5));
        filter.In.HasValue.Should().BeTrue();
    }

    // ---------------- pagination ----------------

    [Fact]
    public void PaginationRequest_DefaultsToTheFirstPageOfTen()
    {
        var request = new BasePaginationRequest();

        request.PageNo.Should().Be(1);
        request.PageSize.Should().Be(10);
        request.SortBy.Should().Be("Id");
        request.SortDescending.Should().BeFalse();
    }

    [Fact]
    public void PaginationRequest_TakesEveryValueFromTheExplicitConstructor()
    {
        var request = new BasePaginationRequest(3, 25, "CreatedDate", true);

        request.PageNo.Should().Be(3);
        request.PageSize.Should().Be(25);
        request.SortBy.Should().Be("CreatedDate");
        request.SortDescending.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(10, 10, 1)]
    [InlineData(11, 10, 2)]
    [InlineData(25, 10, 3)]
    public void QueryResponse_RoundsTheTotalPageCountUp(int totalCount, int pageSize, int expectedPages)
    {
        var response = new QueryResponse<string> { TotalCount = totalCount, PageSize = pageSize };

        response.TotalPages.Should().Be(expectedPages);
    }

    [Fact]
    public void QueryResponse_ReportsNoPagesRatherThanDividingByZero()
    {
        var response = new QueryResponse<string> { TotalCount = 5, PageSize = 0 };

        response.TotalPages.Should().Be(0);
        response.HasNextPage.Should().BeFalse();
    }

    [Fact]
    public void QueryResponse_ReportsTheNeighbouringPages()
    {
        var middle = new QueryResponse<string> { TotalCount = 30, PageSize = 10, PageNo = 2 };
        middle.HasNextPage.Should().BeTrue();
        middle.HasPreviousPage.Should().BeTrue();

        var first = new QueryResponse<string> { TotalCount = 30, PageSize = 10, PageNo = 1 };
        first.HasNextPage.Should().BeTrue();
        first.HasPreviousPage.Should().BeFalse();

        var last = new QueryResponse<string> { TotalCount = 30, PageSize = 10, PageNo = 3 };
        last.HasNextPage.Should().BeFalse();
        last.HasPreviousPage.Should().BeTrue();
    }

    [Fact]
    public void QueryResponse_DefaultsToAnEmptyPageWithNoMessage()
    {
        var response = new QueryResponse<string>();

        response.Items.Should().BeEmpty();
        response.Message.Should().BeNull();
    }

    // ---------------- data change event ----------------

    [Fact]
    public void DataChangeEvent_StampsItselfWithTheCurrentTimeAndCarriesInsertedDocuments()
    {
        var before = DateTime.UtcNow;
        var changeEvent = new DataChangeEvent
        {
            ProjectKey = "project-1",
            CollectionName = "Persons",
            SchemaName = "Person",
            Operation = DataChangeOperation.Inserted,
            Data = [new Dictionary<string, object?> { ["_id"] = "1", ["Name"] = "Ada" }]
        };

        changeEvent.Timestamp.Should().BeOnOrAfter(before);
        changeEvent.ProjectKey.Should().Be("project-1");
        changeEvent.CollectionName.Should().Be("Persons");
        changeEvent.SchemaName.Should().Be("Person");
        changeEvent.Operation.Should().Be(DataChangeOperation.Inserted);
        changeEvent.Data.Should().ContainSingle();
        changeEvent.UpdatedDocuments.Should().BeNull();
    }

    [Fact]
    public void UpdatedDocument_CarriesThePerFieldBeforeAndAfterValues()
    {
        var document = new UpdatedDocument
        {
            DocumentId = "1",
            UpdatedFields =
            [
                new FieldChange { FieldName = "Name", OldValue = "Ada", NewValue = "Grace" },
                new FieldChange { FieldName = "Note", OldValue = null, NewValue = "added" }
            ]
        };

        document.DocumentId.Should().Be("1");
        document.UpdatedFields.Should().HaveCount(2);
        document.UpdatedFields[0].OldValue.Should().Be("Ada");
        document.UpdatedFields[0].NewValue.Should().Be("Grace");
        document.UpdatedFields[1].OldValue.Should().BeNull();
    }

    [Fact]
    public void UpdatedDocument_DefaultsToNoChangedFields()
        => new UpdatedDocument().UpdatedFields.Should().BeEmpty();

    // ---------------- deployment records ----------------

    [Fact]
    public void PostBuildQueue_DefaultsToAnUnnamedProject()
    {
        var queued = new PostBuildQueue
        {
            ProjectKey = "project-1",
            PipelineRunName = "run-9"
        };

        queued.ProjectKey.Should().Be("project-1");
        queued.PipelineRunName.Should().Be("run-9");
        new PostBuildQueue().ProjectKey.Should().BeEmpty();
        new PostBuildQueue().PipelineRunName.Should().BeEmpty();
    }

    [Fact]
    public void PipelineRunStatus_DefaultsToNoTaskRuns()
    {
        var status = new PipelineRunStatus();

        status.TaskRuns.Should().BeEmpty();
        status.Status.Should().BeNull();
        status.Reason.Should().BeNull();
    }

    [Fact]
    public void PipelineRunStatus_CarriesItsTaskRuns()
    {
        var status = new PipelineRunStatus
        {
            Status = "Succeeded",
            Reason = "Completed",
            TaskRuns = [new TaskRunInfo { Name = "run-9-build", TaskName = "build", Status = "Succeeded" }]
        };

        status.Status.Should().Be("Succeeded");
        status.Reason.Should().Be("Completed");
        status.TaskRuns.Should().ContainSingle();
        status.TaskRuns[0].Name.Should().Be("run-9-build");
        status.TaskRuns[0].TaskName.Should().Be("build");
        status.TaskRuns[0].Status.Should().Be("Succeeded");
    }

    [Fact]
    public void TaskRunStatus_DefaultsToUnknown()
    {
        var status = new TaskRunStatus();

        status.Status.Should().Be("Unknown");
        status.PodName.Should().BeNull();
    }

    [Fact]
    public void TaskLogs_DefaultToNoStepsAndCarryThemOnceAssigned()
    {
        new TaskLogs().Steps.Should().BeEmpty();

        var logs = new TaskLogs
        {
            TaskRunName = "run-9-build",
            PodName = "pod-1",
            Status = "Succeeded",
            Steps = new Dictionary<string, string> { ["build"] = "ok" }
        };

        logs.TaskRunName.Should().Be("run-9-build");
        logs.PodName.Should().Be("pod-1");
        logs.Status.Should().Be("Succeeded");
        logs.Steps["build"].Should().Be("ok");
    }

    // ---------------- mutation audit record ----------------

    [Fact]
    public void AuditLogDocument_HasTheObjectAuditLogShape_DetailIsJsonText_NoRecordWhenNull()
    {
        var doc = AuditLogDocument.Build("schema-export", "SchemaExport", "file-1", "user-1", "tenant-1",
            new Dictionary<string, string> { ["FileName"] = "f.json", ["ExportOption"] = "Schema" });

        doc["_id"].IsString.Should().BeTrue();
        foreach (var field in new[] { "CreatedDate", "LastUpdatedDate", "CreatedBy", "LastUpdatedBy", "Language", "OrganizationId", "Tags",
                     "TenantId", "ResourceId", "ResourceType", "UserId", "Action", "Granted", "Detail" })
            doc.Contains(field).Should().BeTrue(field);
        doc["Detail"].IsString.Should().BeTrue();
        doc["Granted"].AsBoolean.Should().BeTrue();
        doc.Contains("Record").Should().BeFalse();
        doc.Contains("IsLatest").Should().BeFalse();
        doc.Contains("Operation").Should().BeFalse();
    }

    [Fact]
    public void AuditLogDocument_WithRecord_KeepsTheDeletedDoc()
    {
        var record = new BsonDocument { { "_id", "p-1" }, { "Name", "Ada" } };
        var doc = AuditLogDocument.Build("data-delete", "DataRecord", "p-1", "user-1", "tenant-1",
            new Dictionary<string, string> { ["CollectionName"] = "Persons", ["SchemaName"] = "Person", ["SchemaId"] = "s-1" }, record);

        doc["Record"]["Name"].AsString.Should().Be("Ada");
        doc["Action"].AsString.Should().Be("data-delete");
        doc["ResourceType"].AsString.Should().Be("DataRecord");
    }

    // ---------------- guid mapping ----------------
}
