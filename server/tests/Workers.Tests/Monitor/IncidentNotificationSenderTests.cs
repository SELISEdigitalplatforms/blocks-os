using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Monitor;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Monitor.DomainService.Alert.Services;
using Monitor.DomainService.Shared.Models;
using Monitor.DomainService.Shared.Services;
using Monitor.DomainService.Tests.Utilities;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// The in-app notifications of incidents the standalone monitor service saved, on a real Mongo (EphemeralMongo). The marks
/// are written here as that service writes them.
/// </summary>
public sealed class IncidentNotificationSenderTests : IDisposable
{
    private static readonly DateTime _now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private readonly IMongoDatabase _database =
        new MongoClient(MongoIntegrationFixture.ConnectionString).GetDatabase("notify_" + Guid.NewGuid().ToString("N")[..12]);
    private readonly Mock<IHttpHelperServices> _http = new();
    private readonly ConcurrentQueue<string> _sent = new();
    private readonly Clock _clock = new() { Now = _now };
    private Func<NotificationResponse?> _answer = () => new NotificationResponse { IsSuccess = true };
    private readonly IncidentNotificationSender _sut;

    private sealed class Clock : TimeProvider
    {
        public DateTime Now { get; set; }

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    public IncidentNotificationSenderTests()
    {
        _http.Setup(h => h.MakeHttpRequest<NotificationResponse>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<HttpMethod>(),
                It.IsAny<object>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>()))
            .ReturnsAsync((string _, string _, HttpMethod _, object payload, Dictionary<string, string> _, string _) =>
            {
                _sent.Enqueue(JsonSerializer.Serialize(payload));
                return (_answer(), new HttpResponseMessage(HttpStatusCode.OK));
            });
        _sut = Create();
        Monitors.InsertOne(new MonitorConfiguration { ItemId = "m1", Name = "Shop", Url = "https://shop.test", TenantId = "p1", CreatedBy = "creator", IsActive = true });
        _database.GetCollection<ProjectPeople>("ProjectPeoples").InsertOne(new ProjectPeople { ItemId = "pp1", TenantId = "p1", UserId = "member" });
    }

    public void Dispose() => _database.Client.DropDatabase(_database.DatabaseNamespace.DatabaseName);

    private IMongoCollection<MonitorConfiguration> Monitors => _database.GetCollection<MonitorConfiguration>("MonitorConfigurations");

    private IMongoCollection<BsonDocument> Incidents => _database.GetCollection<BsonDocument>("MonitorIncidents");

    private IncidentNotificationSender Create()
    {
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>())).Returns(_database);
        var secret = Mock.Of<IBlocksSecret>(s => s.DatabaseConnectionString == "x" && s.RootDatabaseName == "y");
        var alerts = new NotificationAlertService(NullLogger<NotificationAlertService>.Instance, _http.Object, Mock.Of<ICryptoService>(),
            Mock.Of<ITenants>(), new AlertRepoService(provider.Object, secret), new ConfigurationBuilder().Build());
        return new IncidentNotificationSender(provider.Object, secret, PassThroughMonitorDataAccess.Instance, alerts,
            NullLogger<IncidentNotificationSender>.Instance, _clock);
    }

    private void Save(string id, DateTime start, DateTime? end = null, string monitor = "m1", params string[] marks)
    {
        var document = new MonitorIncident
        {
            ItemId = id, MonitorId = monitor, MonitorUrl = "https://shop.test/" + id, ProjectKey = "p1", StartTime = start, EndTime = end,
            IsResolved = end is not null, LastStatusCode = 500, FailureReason = "boom",
        }.ToBsonDocument();
        document["NotificationsUnsent"] = new BsonArray(marks);
        Incidents.InsertOne(document);
    }

    private int MarksOf(string id) => Incidents.Find(new BsonDocument("_id", id)).Single()["NotificationsUnsent"].AsBsonArray.Count;

    [Fact]
    public async Task Down_and_up_are_each_sent_once_to_the_same_people_as_before()
    {
        Save("i1", _now, null, "m1", "Down");

        await _sut.SendWaitingAsync(CancellationToken.None);
        await _sut.SendWaitingAsync(CancellationToken.None);

        _sent.Should().ContainSingle().Which.Should().Contain("Alert: Incident for Monitor").And.Contain("member").And.Contain("creator").And.Contain("boom");
        MarksOf("i1").Should().Be(0);

        await Incidents.UpdateOneAsync(new BsonDocument("_id", "i1"), new BsonDocument
        {
            ["$set"] = new BsonDocument { ["IsResolved"] = true, ["EndTime"] = _now.AddMinutes(5) },
            ["$addToSet"] = new BsonDocument("NotificationsUnsent", "Up"),
        });
        await _sut.SendWaitingAsync(CancellationToken.None);
        await _sut.SendWaitingAsync(CancellationToken.None);

        _sent.Should().HaveCount(2);
        _sent.Last().Should().Contain("Resolved: Incident for Monitor");
        MarksOf("i1").Should().Be(0);
    }

    [Fact]
    public async Task Of_an_outage_that_is_over_only_the_end_is_sent()
    {
        Save("both", _now.AddMinutes(-8), _now, "m1", "Down", "Up");
        Save("api-closed", _now.AddMinutes(-9), _now, "m1", "Down");

        await _sut.SendWaitingAsync(CancellationToken.None);

        _sent.Should().ContainSingle().Which.Should().Contain("Resolved").And.Contain("shop.test/both");
        (MarksOf("both") + MarksOf("api-closed")).Should().Be(0);
    }

    [Fact]
    public async Task Old_ones_and_those_of_deleted_monitors_are_dropped_and_unmarked_incidents_are_left_alone()
    {
        Monitors.InsertOne(new MonitorConfiguration { ItemId = "m2", Name = "Other", TenantId = "p1" });
        Save("old-down", _now.AddHours(-25), null, "m1", "Down");
        Save("old-up", _now.AddHours(-30), _now.AddHours(-25), "m1", "Up");
        Save("gone", _now, null, "deleted", "Down");
        Save("long", _now.AddDays(-3), _now.AddHours(-1), "m2", "Up");
        Incidents.InsertOne(new MonitorIncident { ItemId = "blocks", MonitorId = "m1", StartTime = _now }.ToBsonDocument());

        await _sut.SendWaitingAsync(CancellationToken.None);

        _sent.Should().ContainSingle().Which.Should().Contain("shop.test/long");
        new[] { "old-down", "old-up", "gone", "long" }.Sum(MarksOf).Should().Be(0);
    }

    [Fact]
    public async Task A_failed_one_waits_does_not_hold_up_others_and_is_sent_when_Blocks_is_back_after_hours()
    {
        _answer = () => null;
        Save("i1", _now, null, "m1", "Down");
        await _sut.SendWaitingAsync(CancellationToken.None);
        await _sut.SendWaitingAsync(CancellationToken.None);
        _sent.Should().HaveCount(1, "the second look comes before the minute is over");
        MarksOf("i1").Should().Be(1);

        Save("i2", _now, null, "m1", "Down");
        _answer = () => new NotificationResponse { IsSuccess = true };
        await _sut.SendWaitingAsync(CancellationToken.None);
        MarksOf("i2").Should().Be(0);

        _answer = () => null;
        for (var minute = 0; minute < 6 * 60; minute++)
        {
            _clock.Now = _clock.Now.AddMinutes(1);
            await _sut.SendWaitingAsync(CancellationToken.None);
        }

        _sent.Count.Should().BeLessThan(30, "it asks at most every 15 minutes");
        MarksOf("i1").Should().Be(1);
        _sent.Clear();
        _answer = () => new NotificationResponse { IsSuccess = true };
        _clock.Now = _clock.Now.AddMinutes(15);
        await _sut.SendWaitingAsync(CancellationToken.None);
        _sent.Should().ContainSingle();
        MarksOf("i1").Should().Be(0);
    }

    [Fact]
    public async Task No_resolved_when_the_monitor_is_down_again()
    {
        Save("first", _now.AddMinutes(-20), _now.AddMinutes(-10), "m1", "Up");
        Save("second", _now.AddMinutes(-5), null, "m1", "Down");

        await _sut.SendWaitingAsync(CancellationToken.None);

        _sent.Should().ContainSingle().Which.Should().Contain("Alert").And.Contain("shop.test/second");
        (MarksOf("first") + MarksOf("second")).Should().Be(0);
    }

    [Fact]
    public async Task No_alert_for_an_incident_the_Api_closed_while_others_were_being_sent()
    {
        for (var i = 0; i < 30; i++)
        {
            Monitors.InsertOne(new MonitorConfiguration { ItemId = "x" + i, Name = "x", TenantId = "p1" });
            Save("i" + i, _now.AddMinutes(-30 + i), null, "x" + i, "Down");
        }

        // The Api closes the last one as soon as the first notification goes out.
        _answer = () =>
        {
            Incidents.UpdateOne(new BsonDocument("_id", "i29"), new BsonDocument("$set", new BsonDocument { ["IsResolved"] = true, ["EndTime"] = _now }));
            return new NotificationResponse { IsSuccess = true };
        };
        await _sut.SendWaitingAsync(CancellationToken.None);

        _sent.Should().HaveCount(29).And.NotContain(p => p.Contains("shop.test/i29"));
        MarksOf("i29").Should().Be(0);
    }

    [Fact]
    public async Task Another_worker_goes_on_where_the_first_stopped()
    {
        _answer = () => throw new TimeoutException();
        Save("i1", _now, null, "m1", "Down");
        await _sut.SendWaitingAsync(CancellationToken.None);

        _answer = () => new NotificationResponse { IsSuccess = true };
        await Create().SendWaitingAsync(CancellationToken.None);

        MarksOf("i1").Should().Be(0);
        _sent.Should().HaveCount(2);
    }

    [Fact]
    public async Task The_index_holds_only_marked_incidents_and_is_used()
    {
        await _sut.SendWaitingAsync(CancellationToken.None);

        var index = (await Incidents.Indexes.List().ToListAsync()).Single(i => i["name"] == "NotificationsUnsent_sparse");
        index["sparse"].ToBoolean().Should().BeTrue();
        var plan = await _database.RunCommandAsync<BsonDocument>(new BsonDocument("explain",
            new BsonDocument { ["find"] = "MonitorIncidents", ["filter"] = new BsonDocument("NotificationsUnsent", "Down") }));
        plan.ToString().Should().Contain("IXSCAN");
    }
}
