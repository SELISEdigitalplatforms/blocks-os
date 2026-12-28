using System;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Lmt.Models.Logs;
using Blocks.Lmt.Repositories.Logs;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using Blocks.Genesis;

namespace Shared.Tests.Lmt.Integration
{
    [Collection(MongoIntegrationCollection.Name)]
    public class LogRepositoryTests
    {
        private readonly MongoIntegrationFixture _fixture;

        public LogRepositoryTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        private LogRepository NewRepository()
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.LogConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.LogDatabaseName).Returns(_fixture.DatabaseName);
            var config = new ConfigurationBuilder().Build();
            return new LogRepository(secret.Object, _fixture.DbContextProvider,
                NullLogger<LogRepository>.Instance, config);
        }

        private async Task SeedAsync(string serviceCollection, params BsonDocument[] docs)
        {
            await _fixture.Collection<BsonDocument>(serviceCollection).InsertManyAsync(docs);
        }

        private static BsonDocument Log(string tenantId, DateTime timestamp, string message,
            string level = "Information", string traceId = "t", string spanId = "s")
            => new()
            {
                { "TenantId", tenantId },
                { "Timestamp", timestamp },
                { "Message", message },
                { "Level", level },
                { "TraceId", traceId },
                { "SpanId", spanId }
            };

        [Fact]
        public async Task GetLogs_LiveLogRequest_ReturnsOnlyNewerLogsForTenant()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svc = "svc-" + tenant;
            var baseline = DateTime.UtcNow.AddMinutes(-10);
            await SeedAsync(svc,
                Log(tenant, baseline.AddMinutes(-5), "old"),
                Log(tenant, baseline.AddMinutes(5), "new1"),
                Log(tenant, baseline.AddMinutes(6), "new2"),
                Log("other-tenant", baseline.AddMinutes(7), "wrong-tenant"));

            using var _ = new IntegrationContext(tenant);
            var result = await NewRepository().GetLogs(new LiveLogRequest
            {
                Name = svc,
                LastDate = baseline
            });

            var list = result.ToList();
            list.Should().HaveCount(2);
            list.Should().OnlyContain(l => l.Message == "new1" || l.Message == "new2");
            list.First().Message.Should().Be("new2");
        }

        [Fact]
        public async Task GetLogs_GetLogsRequest_FiltersSearchAndLevelAndPaginates()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svc = "svc-" + tenant;
            var now = DateTime.UtcNow;
            await SeedAsync(svc,
                Log(tenant, now.AddMinutes(-1), "error alpha", level: "Error"),
                Log(tenant, now.AddMinutes(-2), "error beta", level: "Error"),
                Log(tenant, now.AddMinutes(-3), "info gamma", level: "Information"));

            using var _ = new IntegrationContext(tenant);
            var (logs, count) = await NewRepository().GetLogs(new GetLogsRequest
            {
                ServiceName = svc,
                Search = "error",
                Page = 0,
                PageSize = 10,
                Filter = new GetLogsRequestFilter { Level = "Error" }
            });

            count.Should().Be(2);
            logs.Should().OnlyContain(l => l.Level == "Error");
        }

        // Weekend run 2026-11-13, ZAP 40018 on POST Log/GetLogsByDate (search "'(" -> 500): the search
        // is matched as plain text, so regex syntax neither fails the query nor widens the match.
        [Theory]
        [InlineData("a(b")]
        [InlineData("'(")]
        [InlineData(".*")]
        [InlineData("[x")]
        public async Task GetLogs_GetLogsRequest_MatchesSearchAsPlainText(string search)
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svc = "svc-" + tenant;
            var now = DateTime.UtcNow;
            await SeedAsync(svc,
                Log(tenant, now.AddMinutes(-1), $"call {search} failed"),
                Log(tenant, now.AddMinutes(-2), "plain message"));

            using var _ = new IntegrationContext(tenant);
            var (logs, count) = await NewRepository().GetLogs(new GetLogsRequest
            {
                ServiceName = svc,
                Search = search,
                Page = 0,
                PageSize = 10
            });

            count.Should().Be(1);
            logs.Single().Message.Should().Be($"call {search} failed");
        }

        [Fact]
        public async Task GetLogs_GetLogsRequest_FiltersByTraceAndSpanAndDateRange()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svc = "svc-" + tenant;
            var now = DateTime.UtcNow;
            await SeedAsync(svc,
                Log(tenant, now.AddMinutes(-1), "match", traceId: "tr-1", spanId: "sp-1"),
                Log(tenant, now.AddMinutes(-2), "wrong-trace", traceId: "tr-2", spanId: "sp-1"),
                Log(tenant, now.AddYears(-1), "too-old", traceId: "tr-1", spanId: "sp-1"));

            using var _ = new IntegrationContext(tenant);
            var (logs, count) = await NewRepository().GetLogs(new GetLogsRequest
            {
                ServiceName = svc,
                Page = 0,
                PageSize = 10,
                Filter = new GetLogsRequestFilter
                {
                    TraceId = "tr-1",
                    SpanId = "sp-1",
                    StartDate = now.AddDays(-1),
                    EndDate = now
                }
            });

            count.Should().Be(1);
            logs.Single().Message.Should().Be("match");
        }

        [Theory]
        [InlineData("Information", "Information,INFO")]
        [InlineData("Warning", "Warning,WARNING")]
        [InlineData("Error", "Error,ERROR")]
        [InlineData("ERROR", "Error,ERROR")]
        [InlineData("Fatal", "Fatal,CRITICAL")]
        [InlineData("Custom", "Custom")]
        public async Task GetLogs_LevelFilter_MatchesDotNetAndPythonNames(string level, string expected)
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svc = "svc-" + tenant;
            var now = DateTime.UtcNow;
            string[] stored = ["Information", "INFO", "Warning", "WARNING", "Error", "ERROR", "Fatal", "CRITICAL", "Custom"];
            await SeedAsync(svc, [.. stored.Select(name => Log(tenant, now.AddMinutes(-1), "m", level: name))]);

            using var context = new IntegrationContext(tenant);
            var (byDate, _) = await NewRepository().GetLogs(new LogsByDateRequest
            {
                ServiceName = svc,
                PageSize = 20,
                Filter = new LogsByLastDateRequestFilter { Level = level }
            });
            var (paged, _) = await NewRepository().GetLogs(new GetLogsRequest
            {
                ServiceName = svc,
                PageSize = 20,
                Filter = new GetLogsRequestFilter { Level = level }
            });

            byDate.Select(l => l.Level).Should().BeEquivalentTo(expected.Split(','));
            paged.Select(l => l.Level).Should().BeEquivalentTo(expected.Split(','));
        }

        [Fact]
        public async Task GetLogs_LogsByDateRequest_PagesThroughLogsOfOneMillisecond_WithoutLossOrRepeats()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var first = "svc-a-" + tenant;
            var second = "svc-b-" + tenant;
            var moment = new DateTime(2026, 12, 23, 8, 0, 0, 123, DateTimeKind.Utc);
            // More logs in one millisecond than a page holds, spread over two services.
            await SeedAsync(first, [.. Enumerable.Range(0, 7).Select(i => Log(tenant, moment, $"a{i}")),
                Log(tenant, moment.AddMilliseconds(1), "a-newer"), Log(tenant, moment.AddMilliseconds(-1), "a-older")]);
            await SeedAsync(second, [.. Enumerable.Range(0, 5).Select(i => Log(tenant, moment, $"b{i}"))]);

            using var context = new IntegrationContext(tenant);
            var filter = new LogsByLastDateRequestFilter { EndDate = moment.AddMinutes(1) };
            var read = new System.Collections.Generic.List<string>();
            while (read.Count < 50)
            {
                var (logs, _) = await NewRepository().GetLogs(new LogsByDateRequest
                {
                    ServiceNames = [first, second],
                    PageSize = 3,
                    Filter = filter
                });
                var page = logs.ToList();
                if (page.Count == 0) break;
                read.AddRange(page.Select(l => l.Message));
                filter = new LogsByLastDateRequestFilter { EndDate = page[^1].Timestamp, BeforeId = page[^1].Id };
            }

            read.Should().HaveCount(14).And.OnlyHaveUniqueItems();
            read[0].Should().Be("a-newer");
            read[^1].Should().Be("a-older");
        }

        [Fact]
        public async Task GetLogs_LogsByDateRequest_FiltersAndTakesPageSize()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svc = "svc-" + tenant;
            var now = DateTime.UtcNow;
            await SeedAsync(svc,
                Log(tenant, now.AddMinutes(-1), "keep one", level: "Warning"),
                Log(tenant, now.AddMinutes(-2), "keep two", level: "Warning"),
                Log(tenant, now.AddMinutes(-3), "keep three", level: "Warning"),
                Log(tenant, now.AddMinutes(-4), "drop info", level: "Information"));

            using var _ = new IntegrationContext(tenant);
            var (logs, count) = await NewRepository().GetLogs(new LogsByDateRequest
            {
                ServiceName = svc,
                Page = 0,
                PageSize = 2,
                Filter = new LogsByLastDateRequestFilter
                {
                    Level = "Warning",
                    StartDate = now.AddMinutes(-10),
                    EndDate = now
                }
            });

            count.Should().Be(3);
            logs.Should().HaveCount(2);
            logs.Should().OnlyContain(l => l.Level == "Warning");
        }

        [Theory]
        [InlineData("a(b")]
        [InlineData("'(")]
        [InlineData(".*")]
        public async Task GetLogs_LogsByDateRequest_MatchesSearchAsPlainText(string search)
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svc = "svc-" + tenant;
            var now = DateTime.UtcNow;
            await SeedAsync(svc,
                Log(tenant, now.AddMinutes(-1), $"call {search} failed"),
                Log(tenant, now.AddMinutes(-2), "plain message"));

            using var _ = new IntegrationContext(tenant);
            var (logs, count) = await NewRepository().GetLogs(new LogsByDateRequest
            {
                ServiceName = svc,
                Search = search,
                Page = 0,
                PageSize = 10,
                Filter = new LogsByLastDateRequestFilter { StartDate = now.AddMinutes(-10), EndDate = now }
            });

            count.Should().Be(1);
            logs.Single().Message.Should().Be($"call {search} failed");
        }

        [Fact]
        public async Task GetLogs_UsesServiceNamesListWhenNameMissing()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var svcA = "svca-" + tenant;
            var svcB = "svcb-" + tenant;
            var now = DateTime.UtcNow;
            await SeedAsync(svcA, Log(tenant, now.AddMinutes(-1), "from a"));
            await SeedAsync(svcB, Log(tenant, now.AddMinutes(-2), "from b"));

            using var _ = new IntegrationContext(tenant);
            var (logs, count) = await NewRepository().GetLogs(new GetLogsRequest
            {
                ServiceNames = new System.Collections.Generic.List<string> { svcA, svcB },
                Page = 0,
                PageSize = 10
            });

            count.Should().Be(2);
            logs.Should().HaveCount(2);
        }
    }
}
