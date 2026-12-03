using Blocks.Genesis;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Services;

/// <summary>
/// Reads GraphQL request history from the trace store written by
/// <c>Blocks.Genesis.MongoDBTraceExporter</c>: a fixed "Traces" database, one collection per
/// tenant (named after the tenant id), holding one document per completed
/// <see cref="System.Diagnostics.Activity"/>. Only documents carrying the "GatewayOperation" tag
/// (<see cref="GatewayOperationActivity"/>) — i.e. GraphQL query/mutation requests — are returned.
/// </summary>
public class GraphLogHistoryService : IGraphLogHistoryService
{
    // MongoDBTraceExporter always writes here regardless of IBlocksSecret.TraceDatabaseName —
    // that secret exists but is unused by the exporter, so reading from it here would risk
    // pointing at the wrong database. "Traces" matches the exporter's own hardcoded constant.
    private const string TraceDatabaseName = "Traces";
    private const string GatewayOperationAttributePath = "Attributes.GatewayOperation";
    private const string UnknownSchemaName = "(unknown)";
    private const string FailedResponseStatus = "failed";
    private const string UnknownFailureKind = GatewayFailureKind.Unknown;
    private const string RequestSizeAttribute = "request.size.bytes";
    private const string ResponseSizeAttribute = "response.size.bytes";
    private const string SizesField = "Sizes";
    private const string StatusCodesField = "StatusCodes";
    private const string HttpResponseStatusCodeAttribute = "http.response.status_code";
    private const string ResponseStatusCodeAttribute = "response.status.code";
    private const string HistorySortValueField = "__historySortValue";
    private const string GraphQlDocumentErrorMessagePattern =
        "is not an input type|syntax error|does not exist on type|syntax node.*incompatible with the type";

    /// <summary>
    /// Flattens each trace down to just the fields the in-memory aggregation reads — far cheaper
    /// than pulling whole trace documents (query text, headers, security context) to count them.
    ///
    /// It has to be an aggregation rather than a find projection: the payload-size attributes have
    /// dots *inside* their names ("request.size.bytes"), and dot notation cannot address those — a
    /// projection of "Attributes.request.size.bytes" looks for a nested request→size→bytes path and
    /// silently resolves to nothing. $objectToArray turns Attributes into k/v pairs so the keys can
    /// be matched literally.
    /// </summary>
    private static readonly BsonDocument AnalyticsProjection = new()
    {
        { "_id", 0 },
        { "Timestamp", 1 },
        { "Duration", 1 },
        { "SchemaName", $"${GatewayOperationAttributePath}.SchemaName" },
        { "ResponseStatus", $"${GatewayOperationAttributePath}.ResponseStatus" },
        { "FailureKind", $"${GatewayOperationAttributePath}.FailureKind" },
        { "FailureCode", $"${GatewayOperationAttributePath}.FailureCode" },
        { "FailureMessage", $"${GatewayOperationAttributePath}.FailureMessage" },
        { "DocumentCount", $"${GatewayOperationAttributePath}.DocumentCount" },
        { "InAppRequest", $"${GatewayOperationAttributePath}.InAppRequest" },
        { "EntityName", $"${GatewayOperationAttributePath}.EntityName" },
        { "OperationType", $"${GatewayOperationAttributePath}.OperationType" },
        { "Transport", $"${GatewayOperationAttributePath}.Transport" },
        { "PolicyMs", $"${GatewayOperationAttributePath}.PolicyMs" },
        { "ValidationMs", $"${GatewayOperationAttributePath}.ValidationMs" },
        { "DatabaseMs", $"${GatewayOperationAttributePath}.DatabaseMs" },
        { "PublishMs", $"${GatewayOperationAttributePath}.PublishMs" },
        {
            SizesField, new BsonDocument("$filter", new BsonDocument
            {
                { "input", new BsonDocument("$objectToArray", "$Attributes") },
                { "as", "attribute" },
                {
                    "cond", new BsonDocument("$in", new BsonArray
                    {
                        "$$attribute.k",
                        new BsonArray { RequestSizeAttribute, ResponseSizeAttribute },
                    })
                },
            })
        },
        {
            StatusCodesField, new BsonDocument("$filter", new BsonDocument
            {
                { "input", new BsonDocument("$objectToArray", "$Attributes") },
                { "as", "attribute" },
                {
                    "cond", new BsonDocument("$in", new BsonArray
                    {
                        "$$attribute.k",
                        new BsonArray
                        {
                            HttpResponseStatusCodeAttribute,
                            ResponseStatusCodeAttribute,
                        },
                    })
                },
            })
        },
    };

    // Safety cap on how many trace documents a single analytics request will pull into memory for
    // in-process aggregation. A UI-driven date range picker keeps normal usage well under this.
    private const int MaxAnalyticsDocuments = 20_000;

    // Enough rows to show where failures cluster without turning the card into a second log view.
    private const int MaxFailureHotspots = 10;
    private const int MaxDefinedSchemas = 500;
    private const string QueryOperationType = "query";

    /// <summary>
    /// Keeps schema introspection out of the analytics: it is tooling fetching the schema, not data
    /// access, and a single introspection response can outweigh a day of real traffic (76 KB against
    /// a few hundred bytes per query). The flag covers requests logged since it was introduced; the
    /// query-text match covers older traces. It looks for "__schema" specifically — the everyday
    /// "__typename" field must not be mistaken for introspection.
    /// </summary>
    private static readonly FilterDefinition<BsonDocument> NotIntrospection =
        Builders<BsonDocument>.Filter.Not(Builders<BsonDocument>.Filter.Or(
            Builders<BsonDocument>.Filter.Eq($"{GatewayOperationAttributePath}.IsIntrospection", true),
            Builders<BsonDocument>.Filter.Regex(
                $"{GatewayOperationAttributePath}.OperationQuery",
                new BsonRegularExpression("__schema"))));

    private readonly IDbContextProvider _dbContextProvider;
    private readonly IBlocksSecret _blocksSecret;

    public GraphLogHistoryService(IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret)
    {
        _dbContextProvider = dbContextProvider;
        _blocksSecret = blocksSecret;
    }

    /// <inheritdoc />
    public async Task<PaginationResponse<GraphLogHistoryItemResponse>> GetHistoryAsync(GetGraphLogHistoryRequest request)
    {
        var collection = GetTenantTraceCollection();
        var filter = BuildHistoryFilter(request);
        var pageNo = request.PageNo < 1 ? 1 : request.PageNo;
        var pageSize = request.PageSize < 1 ? 10 : request.PageSize;
        var sortDirection = request.SortDescending ? -1 : 1;

        var totalCount = await collection.CountDocumentsAsync(filter);
        var documents = await collection
            .Aggregate()
            .Match(filter)
            .AppendStage<BsonDocument>(new BsonDocument("$set", new BsonDocument(
                HistorySortValueField, GetHistorySortExpression(request.SortBy))))
            .Sort(new BsonDocument
            {
                { HistorySortValueField, sortDirection },
                // Stable paging when several rows have the same displayed value.
                { "_id", sortDirection },
            })
            .Skip((pageNo - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync();

        var items = documents.Select(MapToResponse).ToList();
        return new PaginationResponse<GraphLogHistoryItemResponse>(totalCount, items);
    }

    /// <inheritdoc />
    public async Task<GraphLogAnalyticsResponse> GetAnalyticsAsync(GetGraphLogAnalyticsRequest request)
    {
        var collection = GetTenantTraceCollection();
        var bucketing = GraphLogBucketing.Parse(request.Granularity);
        var utcOffset = GetUtcOffset(request.UtcOffsetMinutes);

        var rangeEndUtc = request.To.HasValue
            ? ToRangeEndExclusive(request.To.Value, utcOffset)
            : DateTime.UtcNow;
        var rangeEndLocal = ToViewerTime(rangeEndUtc, utcOffset);
        var fromLocal = request.From.HasValue
            ? ToViewerTime(ToUtc(request.From.Value, utcOffset), utcOffset)
            : bucketing.DefaultRangeStart(rangeEndLocal);
        var fromUtc = ToUtc(fromLocal, utcOffset);
        // Last instant actually covered by the range — used for bucketing, where an exclusive end
        // would spill one empty bucket past the requested period.
        var toLocal = rangeEndLocal.AddTicks(-1);

        var filter = BuildAnalyticsFilter(request, fromUtc, rangeEndUtc);

        var documents = await collection
            .Aggregate()
            .Match(filter)
            .Limit(MaxAnalyticsDocuments)
            .Project<BsonDocument>(AnalyticsProjection)
            .ToListAsync();

        return new GraphLogAnalyticsResponse
        {
            RequestsOverTime = BuildRequestsOverTime(documents, fromLocal, toLocal, bucketing, utcOffset),
            OperationStats = BuildOperationStats(documents),
            FailureStats = BuildFailureStats(documents),
            FailureHotspots = BuildFailureHotspots(documents),
            SchemaCoverage = BuildSchemaCoverage(documents, await GetDefinedEntityNamesAsync()),
            Timing = BuildTimingBreakdown(documents),
            Latency = BuildLatencySummary(documents),
            LatencyOverTime = BuildLatencyOverTime(documents, fromLocal, toLocal, bucketing, utcOffset),
            Throughput = BuildThroughputSummary(documents),
            ThroughputOverTime = BuildThroughputOverTime(documents, fromLocal, toLocal, bucketing, utcOffset),
        };
    }

    private IMongoCollection<BsonDocument> GetTenantTraceCollection()
    {
        var tenantId = TenantContext.GetTenantId();
        if (string.IsNullOrWhiteSpace(tenantId))
            throw new InvalidOperationException("Unable to resolve tenant for the current request.");

        var database = _dbContextProvider.GetDatabase(_blocksSecret.TraceConnectionString, TraceDatabaseName);
        return database.GetCollection<BsonDocument>(tenantId);
    }

    private static List<GraphLogRequestsOverTimeBucket> BuildRequestsOverTime(
        List<BsonDocument> documents, DateTime from, DateTime to, GraphLogBucketing bucketing,
        TimeSpan utcOffset)
    {
        var buckets = new Dictionary<DateTime, (int Success, int Denied, int Errored)>();
        foreach (var doc in documents)
        {
            var key = bucketing.KeyOf(ToViewerTime(GetDateTime(doc, "Timestamp"), utcOffset));
            var current = buckets.GetValueOrDefault(key);

            buckets[key] = !HasFailed(doc)
                ? (current.Success + 1, current.Denied, current.Errored)
                : GatewayFailureKind.IsDenial(EffectiveFailureKind(doc))
                    ? (current.Success, current.Denied + 1, current.Errored)
                    : (current.Success, current.Denied, current.Errored + 1);
        }

        return bucketing.Range(from, to)
            .Select(cursor =>
            {
                var stats = buckets.GetValueOrDefault(cursor);
                return new GraphLogRequestsOverTimeBucket
                {
                    Date = ToBucketResponseDate(cursor, bucketing, utcOffset),
                    Success = stats.Success,
                    Denied = stats.Denied,
                    Errored = stats.Errored,
                };
            })
            .ToList();
    }

    /// <summary>
    /// Response-time percentiles per bucket, on the same axis as the request counts, so a latency
    /// spike can be lined up against the traffic that caused it.
    /// </summary>
    private static List<GraphLogLatencyBucket> BuildLatencyOverTime(
        List<BsonDocument> documents, DateTime from, DateTime to, GraphLogBucketing bucketing,
        TimeSpan utcOffset)
    {
        var buckets = documents
            .GroupBy(doc => bucketing.KeyOf(ToViewerTime(GetDateTime(doc, "Timestamp"), utcOffset)))
            .ToDictionary(group => group.Key, group => SortedDurations(group));

        return bucketing.Range(from, to)
            .Select(cursor =>
            {
                var durations = buckets.GetValueOrDefault(cursor) ?? [];
                return new GraphLogLatencyBucket
                {
                    Date = ToBucketResponseDate(cursor, bucketing, utcOffset),
                    P50 = Percentile(durations, 50),
                    P95 = Percentile(durations, 95),
                    P99 = Percentile(durations, 99),
                };
            })
            .ToList();
    }

    /// <summary>
    /// Bytes in and out per bucket. Sizes live on the span itself rather than in the
    /// GatewayOperation tag, so they are read straight off the Attributes document.
    /// </summary>
    private static List<GraphLogThroughputBucket> BuildThroughputOverTime(
        List<BsonDocument> documents, DateTime from, DateTime to, GraphLogBucketing bucketing,
        TimeSpan utcOffset)
    {
        var buckets = documents
            .GroupBy(doc => bucketing.KeyOf(ToViewerTime(GetDateTime(doc, "Timestamp"), utcOffset)))
            .ToDictionary(
                group => group.Key,
                group => (
                    Request: group.Sum(doc => RequestSize(doc)),
                    Response: group.Sum(doc => ResponseSize(doc))));

        return bucketing.Range(from, to)
            .Select(cursor =>
            {
                var bytes = buckets.GetValueOrDefault(cursor);
                return new GraphLogThroughputBucket
                {
                    Date = ToBucketResponseDate(cursor, bucketing, utcOffset),
                    RequestBytes = bytes.Request,
                    ResponseBytes = bytes.Response,
                };
            })
            .ToList();
    }

    private static GraphLogThroughputSummary BuildThroughputSummary(List<BsonDocument> documents)
    {
        var requestBytes = documents.Sum(doc => RequestSize(doc));
        var responseBytes = documents.Sum(doc => ResponseSize(doc));

        return new GraphLogThroughputSummary
        {
            RequestBytes = requestBytes,
            ResponseBytes = responseBytes,
            TotalBytes = requestBytes + responseBytes,
        };
    }

    private static int DocumentCount(BsonDocument doc) => (int)GetInt64(doc, "DocumentCount");

    private static bool HasFailed(BsonDocument doc) =>
        GetString(doc, "ResponseStatus") == FailedResponseStatus;

    private static long RequestSize(BsonDocument doc) => SizeOf(doc, RequestSizeAttribute);

    private static long ResponseSize(BsonDocument doc) => SizeOf(doc, ResponseSizeAttribute);

    /// <summary>Reads one payload size out of the k/v pairs <see cref="AnalyticsProjection"/> extracts.</summary>
    private static long SizeOf(BsonDocument doc, string attribute)
    {
        if (!doc.TryGetValue(SizesField, out var value) || value is not BsonArray sizes)
            return 0;

        foreach (var entry in sizes.OfType<BsonDocument>())
        {
            if (GetString(entry, "k") == attribute && entry.TryGetValue("v", out var size) && size.IsNumeric)
                return size.ToInt64();
        }

        return 0;
    }

    private static GraphLogLatencySummary BuildLatencySummary(List<BsonDocument> documents)
    {
        var durations = SortedDurations(documents);
        if (durations.Count == 0)
            return new GraphLogLatencySummary();

        return new GraphLogLatencySummary
        {
            P50 = Percentile(durations, 50),
            P95 = Percentile(durations, 95),
            P99 = Percentile(durations, 99),
            Max = Math.Round(durations[^1], 2),
        };
    }

    private static List<double> SortedDurations(IEnumerable<BsonDocument> documents) =>
        documents.Select(doc => GetDouble(doc, "Duration")).Order().ToList();

    /// <summary>Nearest-rank percentile over an ascending list. Returns 0 for an empty list.</summary>
    private static double Percentile(List<double> sortedDurations, double percentile)
    {
        if (sortedDurations.Count == 0)
            return 0;

        var rank = (int)Math.Ceiling(percentile / 100 * sortedDurations.Count) - 1;
        return Math.Round(sortedDurations[Math.Clamp(rank, 0, sortedDurations.Count - 1)], 2);
    }

    /// <summary>The transport one flattened analytics projection reads as: "rest", otherwise "graphql".</summary>
    private static string TransportOf(BsonDocument doc) => GraphLogTransport.Read(GetString(doc, "Transport"));

    private static List<GraphLogOperationStat> BuildOperationStats(List<BsonDocument> documents) =>
        documents
            .GroupBy(doc =>
            {
                var schemaName = GetString(doc, "SchemaName");
                return string.IsNullOrWhiteSpace(schemaName) ? UnknownSchemaName : schemaName;
            })
            .Select(group =>
            {
                var calls = group.Count();
                var restCalls = group.Count(doc => TransportOf(doc) == GraphLogTransport.Rest);
                var failures = group.Where(HasFailed).ToList();
                var failed = failures.Count;
                var denied = failures.Count(doc => GatewayFailureKind.IsDenial(EffectiveFailureKind(doc)));
                var durations = SortedDurations(group);

                return new GraphLogOperationStat
                {
                    SchemaName = group.Key,
                    Calls = calls,
                    RestCount = restCalls,
                    GraphQLCount = calls - restCalls,
                    Success = calls - failed,
                    Failed = failed,
                    Denied = denied,
                    Errored = failed - denied,
                    ErrorRate = calls == 0 ? 0 : Math.Round((double)failed / calls * 100, 2),
                    AverageDuration = durations.Count == 0 ? 0 : Math.Round(durations.Average(), 2),
                    P95Duration = Percentile(durations, 95),
                    AverageResponseSize = calls == 0 ? 0 : Math.Round(group.Average(doc => (double)ResponseSize(doc)), 2),
                    MaxResponseSize = group.Max(doc => ResponseSize(doc)),
                    TotalBytes = group.Sum(doc => RequestSize(doc) + ResponseSize(doc)),
                    AverageDocumentCount = calls == 0 ? 0 : Math.Round(group.Average(DocumentCount), 2),
                    MaxDocumentCount = group.Max(DocumentCount),
                };
            })
            .OrderByDescending(stat => stat.Calls)
            .ToList();

    /// <summary>
    /// Failed requests grouped by why they failed. Older traces predate the failure classification,
    /// so a failure with no recorded kind counts as "unknown" rather than being dropped.
    /// </summary>
    private static List<GraphLogFailureStat> BuildFailureStats(List<BsonDocument> documents) =>
        documents
            .Where(HasFailed)
            .GroupBy(doc =>
            {
                return EffectiveFailureKind(doc);
            })
            .Select(group => new GraphLogFailureStat { FailureKind = group.Key, Count = group.Count() })
            .OrderByDescending(stat => stat.Count)
            .ToList();

    /// <summary>
    /// Failures cross-tabbed by schema and reason. Capped, because the useful answer is "which few
    /// places is this concentrated in" — a long tail of one-offs is noise on that question.
    /// </summary>
    private static List<GraphLogFailureHotspot> BuildFailureHotspots(List<BsonDocument> documents) =>
        documents
            .Where(HasFailed)
            .GroupBy(doc =>
            {
                var schemaName = GetString(doc, "SchemaName");
                return (
                    SchemaName: string.IsNullOrWhiteSpace(schemaName) ? UnknownSchemaName : schemaName,
                    FailureKind: EffectiveFailureKind(doc));
            })
            .Select(group => new GraphLogFailureHotspot
            {
                SchemaName = group.Key.SchemaName,
                FailureKind = group.Key.FailureKind,
                Count = group.Count(),
                ExternalCount = group.Count(doc => !GetBool(doc, "InAppRequest")),
            })
            .OrderByDescending(hotspot => hotspot.Count)
            .ThenBy(hotspot => hotspot.SchemaName, StringComparer.Ordinal)
            .Take(MaxFailureHotspots)
            .ToList();

    /// <summary>
    /// Mean time per phase. "Other" is what the measured phases leave over — clamped at zero,
    /// because a trace written before a phase was instrumented would otherwise make it negative.
    /// </summary>
    private static GraphLogTimingBreakdown BuildTimingBreakdown(List<BsonDocument> documents)
    {
        if (documents.Count == 0)
            return new GraphLogTimingBreakdown();

        double Mean(string field) => Math.Round(documents.Average(doc => GetDouble(doc, field)), 2);

        var total = Mean("Duration");
        var policy = Mean("PolicyMs");
        var validation = Mean("ValidationMs");
        var database = Mean("DatabaseMs");
        var publish = Mean("PublishMs");

        return new GraphLogTimingBreakdown
        {
            AverageTotal = total,
            AveragePolicy = policy,
            AverageValidation = validation,
            AverageDatabase = database,
            AveragePublish = publish,
            AverageOther = Math.Round(Math.Max(0, total - policy - validation - database - publish), 2),
        };
    }

    /// <summary>
    /// Traffic per entity schema, zero-filled across every schema the tenant has defined. The
    /// zero rows are the point: the trace store can only show what was called, so "never called"
    /// has to come from the schema definitions.
    /// </summary>
    private static List<GraphLogSchemaCoverage> BuildSchemaCoverage(
        List<BsonDocument> documents, List<string> definedEntityNames)
    {
        var traffic = documents
            .Where(doc => !string.IsNullOrWhiteSpace(GetString(doc, "EntityName")))
            .GroupBy(doc => GetString(doc, "EntityName"))
            .ToDictionary(
                group => group.Key,
                group => (
                    Queries: group.Count(doc => GetString(doc, "OperationType") == QueryOperationType),
                    Mutations: group.Count(doc => GetString(doc, "OperationType") != QueryOperationType)));

        // Schemas seen in traces but no longer defined (renamed or deleted) still belong in the
        // table — dropping them would quietly under-report the traffic.
        var entityNames = definedEntityNames.Union(traffic.Keys, StringComparer.Ordinal);

        return entityNames
            .Select(entityName =>
            {
                var counts = traffic.GetValueOrDefault(entityName);
                return new GraphLogSchemaCoverage
                {
                    EntityName = entityName,
                    Calls = counts.Queries + counts.Mutations,
                    Queries = counts.Queries,
                    Mutations = counts.Mutations,
                };
            })
            .OrderByDescending(coverage => coverage.Calls)
            .ThenBy(coverage => coverage.EntityName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Entity schema names defined for the current tenant — DTOs are excluded because they are not
    /// callable, so they could never appear in the traffic this is compared against.
    /// </summary>
    private async Task<List<string>> GetDefinedEntityNamesAsync()
    {
        var filter = new BsonDocument
        {
            { nameof(SchemaDefinition.SchemaType), (int)SchemaType.Entity },
            { nameof(SchemaDefinition.IsDeleted), false },
        };
        var projection = Builders<BsonDocument>.Projection
            .Include(nameof(SchemaDefinition.SchemaName))
            .Exclude("_id");

        var schemas = await GetTenantSchemaCollection()
            .Find(filter)
            .Project(projection)
            .Limit(MaxDefinedSchemas)
            .ToListAsync();

        return schemas
            .Select(schema => GetString(schema, nameof(SchemaDefinition.SchemaName)))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The current tenant's schema definitions. Resolved the same explicit way as the trace
    /// collection: a project's data lives in its own database, keyed by tenant id.
    /// </summary>
    private IMongoCollection<BsonDocument> GetTenantSchemaCollection()
    {
        var tenantId = TenantContext.GetTenantId();
        if (string.IsNullOrWhiteSpace(tenantId))
            throw new InvalidOperationException("Unable to resolve tenant for the current request.");

        // Matches DbRepository's own convention of pluralising the entity type name.
        return _dbContextProvider
            .GetDatabase(tenantId)
            .GetCollection<BsonDocument>($"{nameof(SchemaDefinition)}s");
    }

    internal static FilterDefinition<BsonDocument> BuildHistoryFilter(GetGraphLogHistoryRequest request)
    {
        var builder = Builders<BsonDocument>.Filter;
        var filters = new List<FilterDefinition<BsonDocument>> { builder.Exists(GatewayOperationAttributePath) };

        if (!request.IncludeBlocksConsole)
            filters.Add(builder.Eq($"{GatewayOperationAttributePath}.InAppRequest", true));

        if (!string.IsNullOrWhiteSpace(request.SchemaName))
            filters.Add(builder.Eq($"{GatewayOperationAttributePath}.SchemaName", request.SchemaName));

        if (!string.IsNullOrWhiteSpace(request.EntityName))
            filters.Add(builder.Eq($"{GatewayOperationAttributePath}.EntityName", request.EntityName));

        if (BuildTransportFilter(builder, request.Transport) is { } transportFilter)
            filters.Add(transportFilter);

        if (!string.IsNullOrWhiteSpace(request.OperationType))
            filters.Add(builder.Eq($"{GatewayOperationAttributePath}.OperationType", request.OperationType));

        if (!string.IsNullOrWhiteSpace(request.ResponseStatus))
            filters.Add(builder.Eq($"{GatewayOperationAttributePath}.ResponseStatus", request.ResponseStatus));

        if (!string.IsNullOrWhiteSpace(request.Outcome))
        {
            var responseStatusPath = $"{GatewayOperationAttributePath}.ResponseStatus";
            var denial = BuildDenialFilter(builder);
            filters.Add(request.Outcome.ToLowerInvariant() switch
            {
                "allowed" => builder.Eq(responseStatusPath, "success"),
                "denied" => builder.And(
                    builder.Eq(responseStatusPath, FailedResponseStatus), denial),
                "error" => builder.And(
                    builder.Eq(responseStatusPath, FailedResponseStatus), builder.Not(denial)),
                _ => builder.Empty,
            });
        }

        if (request.StatusCode.HasValue)
        {
            filters.Add(new BsonDocument("$expr", new BsonDocument("$eq", new BsonArray
            {
                GetStatusCodeExpression(),
                request.StatusCode.Value,
            })));
        }

        if (!string.IsNullOrWhiteSpace(request.FailureKind))
        {
            var failureKindPath = $"{GatewayOperationAttributePath}.FailureKind";
            var documentFailure = BuildGraphQlDocumentFailureFilter(builder);

            // Compatibility for traces written before HC document errors were correctly tagged.
            // It also makes the reason filter agree with the normalized value returned in each row.
            filters.Add(request.FailureKind switch
            {
                GatewayFailureKind.SyntaxError => builder.Or(
                    builder.Eq(failureKindPath, GatewayFailureKind.SyntaxError),
                    documentFailure),
                GatewayFailureKind.BadRequest => builder.And(
                    builder.Eq(failureKindPath, GatewayFailureKind.BadRequest),
                    builder.Not(documentFailure)),
                GatewayFailureKind.Unhandled => builder.And(
                    builder.Eq(failureKindPath, GatewayFailureKind.Unhandled),
                    builder.Not(documentFailure)),
                _ => builder.Eq(failureKindPath, request.FailureKind),
            });
        }

        var utcOffset = GetUtcOffset(request.UtcOffsetMinutes);

        if (request.From.HasValue)
            filters.Add(builder.Gte("Timestamp", ToUtc(request.From.Value, utcOffset)));

        if (request.To.HasValue)
            filters.Add(builder.Lt("Timestamp", ToRangeEndExclusive(request.To.Value, utcOffset)));

        return builder.And(filters);
    }

    internal static FilterDefinition<BsonDocument> BuildAnalyticsFilter(
        GetGraphLogAnalyticsRequest request,
        DateTime fromUtc,
        DateTime rangeEndUtc)
    {
        var builder = Builders<BsonDocument>.Filter;
        var filters = new List<FilterDefinition<BsonDocument>>
        {
            builder.Exists(GatewayOperationAttributePath),
            builder.Gte("Timestamp", fromUtc),
            builder.Lt("Timestamp", rangeEndUtc),
            NotIntrospection,
        };

        if (!request.IncludeBlocksConsole)
            filters.Add(builder.Eq($"{GatewayOperationAttributePath}.InAppRequest", true));

        if (BuildTransportFilter(builder, request.Transport) is { } transportFilter)
            filters.Add(transportFilter);

        return builder.And(filters);
    }

    /// <summary>
    /// Narrows to one transport, or returns null for "no filter". "graphql" is everything that is
    /// not "rest" — including entries with no Transport at all (<c>$ne</c> matches a missing
    /// field), because those predate the field and were all GraphQL.
    /// </summary>
    private static FilterDefinition<BsonDocument>? BuildTransportFilter(
        FilterDefinitionBuilder<BsonDocument> builder, string? transport)
    {
        if (string.IsNullOrWhiteSpace(transport))
            return null;

        var path = $"{GatewayOperationAttributePath}.Transport";
        return string.Equals(transport, GraphLogTransport.Rest, StringComparison.OrdinalIgnoreCase)
            ? builder.Eq(path, GraphLogTransport.Rest)
            : builder.Ne(path, GraphLogTransport.Rest);
    }

    private static FilterDefinition<BsonDocument> BuildDenialFilter(
        FilterDefinitionBuilder<BsonDocument> builder)
    {
        var failureKindPath = $"{GatewayOperationAttributePath}.FailureKind";
        return builder.In(failureKindPath, new[]
        {
            GatewayFailureKind.Authentication,
            GatewayFailureKind.Authorization,
            GatewayFailureKind.Validation,
        });
    }

    private static FilterDefinition<BsonDocument> BuildGraphQlDocumentFailureFilter(
        FilterDefinitionBuilder<BsonDocument> builder) =>
        builder.Or(
            builder.Regex(
                $"{GatewayOperationAttributePath}.FailureCode",
                new BsonRegularExpression("^HC")),
            builder.Regex(
                $"{GatewayOperationAttributePath}.FailureMessage",
                new BsonRegularExpression(GraphQlDocumentErrorMessagePattern, "i")));

    /// <summary>Allowlisted sort expressions for the columns exposed by request history.</summary>
    internal static BsonValue GetHistorySortExpression(string? sortBy) =>
        sortBy?.ToLowerInvariant() switch
        {
            "schema" => $"${GatewayOperationAttributePath}.SchemaName",
            "type" => $"${GatewayOperationAttributePath}.OperationType",
            "status" => GetOutcomeExpression(),
            "code" => GetStatusCodeExpression(),
            "duration" => "$Duration",
            "size" => GetLiteralAttributeExpression(ResponseSizeAttribute),
            "source" => $"${GatewayOperationAttributePath}.InAppRequest",
            _ => "$Timestamp",
        };

    private static BsonDocument GetOutcomeExpression()
    {
        var responseStatus = $"${GatewayOperationAttributePath}.ResponseStatus";
        var failureKind = $"${GatewayOperationAttributePath}.FailureKind";
        var isDenied = new BsonDocument("$in", new BsonArray
        {
            failureKind,
            new BsonArray
            {
                GatewayFailureKind.Authentication,
                GatewayFailureKind.Authorization,
                GatewayFailureKind.Validation,
            },
        });

        return new BsonDocument("$switch", new BsonDocument
        {
            {
                "branches", new BsonArray
                {
                    new BsonDocument
                    {
                        { "case", new BsonDocument("$eq", new BsonArray { responseStatus, "success" }) },
                        { "then", "allowed" },
                    },
                    new BsonDocument
                    {
                        { "case", isDenied },
                        { "then", "denied" },
                    },
                }
            },
            { "default", "error" },
        });
    }

    private static BsonDocument GetStatusCodeExpression() => new("$ifNull", new BsonArray
    {
        GetLiteralAttributeExpression(HttpResponseStatusCodeAttribute),
        GetLiteralAttributeExpression(ResponseStatusCodeAttribute),
        0,
    });

    private static BsonDocument GetLiteralAttributeExpression(string field) => new("$getField", new BsonDocument
    {
        { "field", field },
        { "input", "$Attributes" },
    });

    /// <summary>
    /// Browser offsets are local-minus-UTC. Limit them to the range of real civil time zones so a
    /// malformed query cannot overflow date arithmetic.
    /// </summary>
    internal static TimeSpan GetUtcOffset(int? minutes) =>
        TimeSpan.FromMinutes(Math.Clamp(minutes ?? 0, -12 * 60, 14 * 60));

    /// <summary>Turns a stored UTC instant into the viewer's local wall-clock time.</summary>
    internal static DateTime ToViewerTime(DateTime value, TimeSpan utcOffset)
    {
        var utc = value.Kind == DateTimeKind.Utc
            ? value
            : value.ToUniversalTime();
        return DateTime.SpecifyKind(utc.Add(utcOffset), DateTimeKind.Unspecified);
    }

    /// <summary>
    /// Traces are stored as UTC instants, while date-picker values bind as unspecified local
    /// calendar times. Convert only those unspecified values with the supplied viewer offset.
    /// </summary>
    internal static DateTime ToUtc(DateTime value, TimeSpan utcOffset) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value.Subtract(utcOffset), DateTimeKind.Utc),
    };

    /// <summary>
    /// Exclusive upper bound for a requested range. A date-only "To" binds to midnight, so comparing
    /// against it directly would drop everything that happened during that last day; expand it to the
    /// start of the following day instead.
    /// </summary>
    internal static DateTime ToRangeEndExclusive(DateTime value, TimeSpan utcOffset)
    {
        var exclusiveLocal = value.TimeOfDay == TimeSpan.Zero ? value.AddDays(1) : value;
        return ToUtc(exclusiveLocal, utcOffset);
    }

    /// <summary>
    /// Daily and weekly values are calendar labels, so preserve their local date in the wire value.
    /// Hourly values are instants and must convert back to UTC for the browser to render locally.
    /// </summary>
    internal static DateTime ToBucketResponseDate(
        DateTime localBucket, GraphLogBucketing bucketing, TimeSpan utcOffset) =>
        bucketing == GraphLogBucketing.Hourly
            ? ToUtc(localBucket, utcOffset)
            : DateTime.SpecifyKind(localBucket, DateTimeKind.Utc);

    private static GraphLogHistoryItemResponse MapToResponse(BsonDocument doc)
    {
        var attributes = GetNestedDocument(doc, "Attributes");
        var gatewayOperation = GetNestedDocument(attributes, "GatewayOperation");
        var statusCode = GetStatusCode(attributes);

        return new GraphLogHistoryItemResponse
        {
            TraceId = GetString(doc, "TraceId"),
            Timestamp = GetDateTime(doc, "Timestamp"),
            StartTime = GetDateTime(doc, "StartTime"),
            EndTime = GetDateTime(doc, "EndTime"),
            Duration = GetDouble(doc, "Duration"),
            OperationName = GetString(doc, "OperationName"),
            StatusDescription = GetString(doc, "StatusDescription"),
            SchemaName = GetString(gatewayOperation, "SchemaName"),
            Transport = GraphLogTransport.Read(GetString(gatewayOperation, "Transport")),
            EntityName = GetString(gatewayOperation, "EntityName"),
            CollectionName = GetString(gatewayOperation, "CollectionName"),
            OperationType = GetString(gatewayOperation, "OperationType"),
            OperationQuery = GetString(gatewayOperation, "OperationQuery"),
            MongoQuery = GetString(gatewayOperation, "MongoQuery"),
            ResponseStatus = GetString(gatewayOperation, "ResponseStatus"),
            FailureKind = NormalizeFailureKind(
                GetString(gatewayOperation, "FailureKind"),
                GetString(gatewayOperation, "FailureCode"),
                statusCode,
                GetString(gatewayOperation, "FailureMessage")),
            FailureCode = GetString(gatewayOperation, "FailureCode"),
            FailureMessage = GetString(gatewayOperation, "FailureMessage"),
            StatusCode = statusCode,
            // Payload sizes are span-level attributes written by the request pipeline, not part of
            // the GatewayOperation tag. Their keys contain dots, so they're read off the Attributes
            // document by key rather than as a nested path.
            RequestSize = GetInt64(attributes, "request.size.bytes"),
            ResponseSize = GetInt64(attributes, "response.size.bytes"),
            DatabaseResponseSize = GetInt64(gatewayOperation, "ResponseSize"),
            DocumentCount = (int)GetInt64(gatewayOperation, "DocumentCount"),
            UserAgent = GetString(attributes, "user_agent.original"),
            PolicyMs = GetDouble(gatewayOperation, "PolicyMs"),
            ValidationMs = GetDouble(gatewayOperation, "ValidationMs"),
            DatabaseMs = GetDouble(gatewayOperation, "DatabaseMs"),
            PublishMs = GetDouble(gatewayOperation, "PublishMs"),
            InAppRequest = GetBool(gatewayOperation, "InAppRequest"),
            IsIntrospection = GetBool(gatewayOperation, "IsIntrospection")
                || GetString(gatewayOperation, "OperationQuery").Contains("__schema", StringComparison.Ordinal),
            Batch = GetBatch(gatewayOperation),
        };
    }

    /// <summary>The batch part of a REST batch's entry; null for every other entry (none stored).</summary>
    private static GraphLogBatchResponse? GetBatch(BsonDocument gatewayOperation)
    {
        if (!gatewayOperation.TryGetValue("Batch", out var value) || value is not BsonDocument batch)
            return null;

        var operations = batch.TryGetValue("Operations", out var lines) && lines is BsonArray array
            ? array.OfType<BsonDocument>().Select(line => new GraphLogBatchOperationResponse
            {
                Index = (int)GetInt64(line, "Index"),
                Id = line.TryGetValue("Id", out var id) && id.IsString ? id.AsString : null,
                Schema = GetString(line, "Schema"),
                Op = GetString(line, "Op"),
                Status = GetString(line, "Status"),
                RowsAffected = GetInt64(line, "RowsAffected"),
            }).ToList()
            : [];

        return new GraphLogBatchResponse
        {
            Atomic = GetBool(batch, "Atomic"),
            Outcome = GetString(batch, "Outcome"),
            Attempts = (int)GetInt64(batch, "Attempts"),
            Operations = operations,
        };
    }

    /// <summary>
    /// The reply's HTTP status code. Two attributes carry it — ASP.NET writes
    /// "http.response.status_code" and the gateway pipeline "response.status.code" — and a given
    /// span may only have one of them.
    /// </summary>
    private static int GetStatusCode(BsonDocument attributes)
    {
        var code = GetInt64(attributes, "http.response.status_code");
        if (code == 0)
            code = GetInt64(attributes, "response.status.code");

        return (int)code;
    }

    /// <summary>
    /// Returns the reader-facing reason. Besides enforcing that only a 5xx is a server error, this
    /// repairs already-stored HC document failures that older writers tagged as unknown/unhandled.
    /// </summary>
    internal static string NormalizeFailureKind(
        string failureKind,
        string failureCode,
        int statusCode,
        string failureMessage = "")
    {
        if (GatewayFailureKind.IsGraphQlDocumentError(failureCode, failureMessage))
            return GatewayFailureKind.SyntaxError;

        // Specific classifications always win. Status is only a recovery signal for the old
        // placeholder value; a truly absent reason remains Unknown as advertised by the UI.
        if (failureKind == GatewayFailureKind.Unknown)
        {
            return statusCode switch
            {
                400 => GatewayFailureKind.BadRequest,
                401 => GatewayFailureKind.Authentication,
                403 => GatewayFailureKind.Authorization,
                >= 500 and <= 599 => GatewayFailureKind.Unhandled,
                _ => UnknownFailureKind,
            };
        }

        if (failureKind == GatewayFailureKind.Unhandled
            && !GatewayFailureKind.IsServerErrorStatus(statusCode))
            return UnknownFailureKind;

        return string.IsNullOrWhiteSpace(failureKind) ? UnknownFailureKind : failureKind;
    }

    /// <summary>Normalized reason for one flattened analytics projection.</summary>
    private static string EffectiveFailureKind(BsonDocument doc) => NormalizeFailureKind(
        GetString(doc, "FailureKind"),
        GetString(doc, "FailureCode"),
        GetProjectedStatusCode(doc),
        GetString(doc, "FailureMessage"));

    private static int GetProjectedStatusCode(BsonDocument doc)
    {
        if (!doc.TryGetValue(StatusCodesField, out var value) || value is not BsonArray statuses)
            return 0;

        var entries = statuses.OfType<BsonDocument>().ToList();
        var statusCode = GetProjectedAttribute(entries, HttpResponseStatusCodeAttribute);
        if (statusCode == 0)
            statusCode = GetProjectedAttribute(entries, ResponseStatusCodeAttribute);

        return (int)statusCode;
    }

    private static long GetProjectedAttribute(IEnumerable<BsonDocument> attributes, string key)
    {
        foreach (var attribute in attributes)
        {
            if (GetString(attribute, "k") == key
                && attribute.TryGetValue("v", out var value)
                && value.IsNumeric)
                return value.ToInt64();
        }

        return 0;
    }

    private static BsonDocument GetNestedDocument(BsonDocument doc, string field) =>
        doc.TryGetValue(field, out var value) && value is BsonDocument nested ? nested : new BsonDocument();

    private static string GetString(BsonDocument doc, string field) =>
        doc.TryGetValue(field, out var value) && value.IsString ? value.AsString : string.Empty;

    private static DateTime GetDateTime(BsonDocument doc, string field) =>
        doc.TryGetValue(field, out var value) && value.IsValidDateTime ? value.ToUniversalTime() : default;

    private static double GetDouble(BsonDocument doc, string field) =>
        doc.TryGetValue(field, out var value) && value.IsNumeric ? value.ToDouble() : 0;

    private static long GetInt64(BsonDocument doc, string field) =>
        doc.TryGetValue(field, out var value) && value.IsNumeric ? value.ToInt64() : 0;

    private static bool GetBool(BsonDocument doc, string field) =>
        doc.TryGetValue(field, out var value) && value.IsBoolean && value.AsBoolean;
}
