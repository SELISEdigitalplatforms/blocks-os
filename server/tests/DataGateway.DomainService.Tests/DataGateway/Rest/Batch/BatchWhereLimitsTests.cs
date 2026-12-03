using System.Text;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using DataGateway.Rest.Parsing;
using FluentAssertions;
using static DataGateway.DomainService.Tests.Rest.RestTestEntity;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>
/// The schema-free <c>where</c> limit check of the batch pre-checks gives the same answer as <see cref="JsonWhereReader"/>
/// (which reads the schema) on every depth and condition case of <c>JsonWhereReaderTests</c>, and on a few more shapes:
/// over a limit for both, or within it for both, with the reader's own message.
/// </summary>
public class BatchWhereLimitsTests
{
    private const string DepthMessage = "nested more than";
    private const string ConditionsMessage = "conditions.";

    /// <summary>The reader's answer on the limits: its limit message, or null when it accepted the filter or refused it for another reason.</summary>
    private static string? ReaderLimit(string json, RestLimits limits)
    {
        try
        {
            JsonWhereReader.Read(Json(json), Order(), limits);
            return null;
        }
        catch (RestRequestException ex) when (ex.Message.Contains(DepthMessage) || ex.Message.EndsWith(ConditionsMessage))
        {
            return ex.Message;
        }
    }

    private static void ShouldMatchTheReader(string json, RestLimits limits, bool overLimit)
    {
        var reader = ReaderLimit(json, limits);
        var counter = BatchWhereLimits.Check(Json(json), limits);

        (reader is not null).Should().Be(overLimit, "the reader's own answer on {0}", json);
        counter.Should().Be(reader, "the schema-free check answers as the reader on {0}", json);
    }

    // ---- the depth and condition cases of JsonWhereReaderTests ----

    [Theory]
    [InlineData("""{ "and": [{ "or": [{ "Name": { "eq": "a" } }] }] }""", false)]
    [InlineData("""{ "and": [{ "or": [{ "and": [{ "Name": { "eq": "a" } }] }] }] }""", true)]
    [InlineData("""{ "and": [{ "or": [{ "Ship": { "City": { "eq": "a" } } }] }] }""", true)]
    public void DepthOverLimit_Cases(string json, bool overLimit) =>
        ShouldMatchTheReader(json, new RestLimits { MaxWhereDepth = 3 }, overLimit);

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    public void DepthOverDefaultLimit_Cases(int depth, bool overLimit) =>
        ShouldMatchTheReader(Nested(depth), new RestLimits(), overLimit);

    [Theory]
    [InlineData(100, false)]
    [InlineData(101, true)]
    public void ConditionsOverDefaultLimit_Cases(int conditions, bool overLimit) =>
        ShouldMatchTheReader(OrOf(conditions), new RestLimits(), overLimit);

    [Theory]
    [InlineData("""{ "Name": { "eq": "a" }, "Age": { "gt": 1 } }""", false)]
    [InlineData("""{ "Name": { "eq": "a", "neq": "b" }, "Age": { "gt": 1 } }""", true)]
    public void ConditionsOverLimit_Cases(string json, bool overLimit) =>
        ShouldMatchTheReader(json, new RestLimits { MaxWhereConditions = 2 }, overLimit);

    // ---- more shapes ----

    [Theory]
    [InlineData("""{ "Ship": { "City": { "eq": "a" } } }""", 2, false)]
    [InlineData("""{ "Ship": { "City": { "eq": "a" } } }""", 1, true)]
    [InlineData("""{ "or": [{ "Ship": { "City": { "eq": "a" } } }] }""", 3, false)]
    [InlineData("""{ "or": [{ "Ship": { "City": { "eq": "a" } } }] }""", 2, true)]
    [InlineData("""{ "Location": { "near": { "geometry": { "type": "Point", "coordinates": [1, 2] }, "maxDistanceMeters": 5 } } }""", 1, false)]
    [InlineData("""{ "Name": { "in": ["a", "b"] }, "Status": { "nin": ["Closed"] } }""", 1, false)]
    public void Depth_MoreShapes(string json, int maxDepth, bool overLimit) =>
        ShouldMatchTheReader(json, new RestLimits { MaxWhereDepth = maxDepth }, overLimit);

    [Theory]
    [InlineData("""{ "Ship": { "City": { "eq": "a", "neq": "b" }, "Zip": { "gt": 1 } } }""", 2, true)]
    [InlineData("""{ "Ship": { "City": { "eq": "a" }, "Zip": { "gt": 1, "lt": 9 } } }""", 3, false)]
    [InlineData("""{ "and": [{ "Age": { "gte": 1, "lte": 9 } }, { "Name": { "startsWith": "a" } }] }""", 2, true)]
    [InlineData("""{ "and": [{ "Age": { "gte": 1, "lte": 9 } }, { "Name": { "startsWith": "a" } }] }""", 3, false)]
    public void Conditions_MoreShapes(string json, int maxConditions, bool overLimit) =>
        ShouldMatchTheReader(json, new RestLimits { MaxWhereConditions = maxConditions }, overLimit);

    [Fact]
    public void DepthIsCheckedBeforeConditions_AsTheReaderMeetsThem()
    {
        var limits = new RestLimits { MaxWhereDepth = 2, MaxWhereConditions = 1 };

        ShouldMatchTheReader("""{ "Name": { "eq": "a", "neq": "b" }, "and": [{ "or": [{ "Age": { "eq": 1 } }] }] }""", limits, overLimit: true);
        ShouldMatchTheReader("""{ "and": [{ "or": [{ "Age": { "eq": 1 } }] }], "Name": { "eq": "a", "neq": "b" } }""", limits, overLimit: true);
    }

    [Fact]
    public void RefObjects_AreValues()
    {
        BatchWhereLimits.Check(Json("""{ "ItemId": { "eq": { "$ref": "a.itemId" } } }"""), new RestLimits { MaxWhereDepth = 1, MaxWhereConditions = 1 })
            .Should().BeNull();
    }

    [Fact]
    public void ShapesTheReaderRefusesForOtherReasons_AreLeftToIt()
    {
        var limits = new RestLimits();

        BatchWhereLimits.Check(Json("""{ "Name": "a" }"""), limits).Should().BeNull();
        BatchWhereLimits.Check(Json("""{ "Name": {} }"""), limits).Should().BeNull();
        BatchWhereLimits.Check(Json("""{ "or": {} }"""), limits).Should().BeNull();
        BatchWhereLimits.Check(Json("""[]"""), limits).Should().BeNull();
    }

    private static string Nested(int depth)
    {
        var json = """{ "Name": { "eq": "a" } }""";
        for (var i = 1; i < depth; i++)
            json = $$"""{ "and": [{{json}}] }""";
        return json;
    }

    private static string OrOf(int conditions)
    {
        var builder = new StringBuilder("""{ "or": [""");
        for (var i = 0; i < conditions; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append($$"""{ "Age": { "eq": {{i}} } }""");
        }
        return builder.Append("] }").ToString();
    }
}
