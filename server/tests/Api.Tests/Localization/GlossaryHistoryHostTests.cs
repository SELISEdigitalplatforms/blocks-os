#pragma warning disable CA2007 // Test code: awaits keep xUnit's context (xUnit1030 forbids ConfigureAwait(false)).
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Api.Tests.Localization;

/// <summary>
/// SPEC40 through the real Api host: the <c>/api/localization/Glossary/History</c> and <c>/Restore</c> routes, query
/// binding of repeated <c>Actions</c>, the JSON shape of 6.4, and Genesis's <c>ProtectedEndPoint</c> gate on Restore (C11).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class GlossaryHistoryHostTests(ApiFactory api)
{
    private const string HistoryPath = "/api/localization/Glossary/History";
    private const string RestorePath = "/api/localization/Glossary/Restore";
    private const string GlossarySave = "blocks-localization::glossary::save";

    private IMongoCollection<GlossaryHistoryEntry> History =>
        api.RootDatabase.GetCollection<GlossaryHistoryEntry>(GlossaryHistoryRepository.CollectionName);

    private static HttpRequestMessage Request(HttpMethod method, string path, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) request.Content = JsonContent.Create(body);
        return request;
    }

    private async Task SeedPermissionAsync(string resource)
    {
        var permissions = api.RootDatabase.GetCollection<BsonDocument>("Permissions");
        var row = new BsonDocument { { "Resource", resource }, { "OrganizationId", "default" } };
        await permissions.ReplaceOneAsync(row, row, new ReplaceOptions { IsUpsert = true });
    }

    private static GlossaryHistoryEntry Entry(string glossaryId, string action, int minute, GlossarySnapshot? before, GlossarySnapshot? after) => new()
    {
        ItemId = Guid.NewGuid().ToString(),
        GlossaryId = glossaryId,
        GlossaryName = (after ?? before)?.Name,
        Action = action,
        Source = GlossaryHistorySources.Save,
        OperationId = "op-" + minute,
        UserId = null,
        CreateDate = new DateTime(2026, 12, 1, 9, minute, 0, DateTimeKind.Utc),
        Before = before,
        After = after,
        ChangedFields = GlossaryHistoryDiff.Diff(before, after).Select(c => c.Field).ToList(),
        StatusBefore = GlossaryHistoryDiff.EffectiveStatus(before?.ToEntity()),
        StatusAfter = GlossaryHistoryDiff.EffectiveStatus(after?.ToEntity())
    };

    private static GlossarySnapshot Snapshot(string german) => new()
    {
        Name = "Workspace",
        SchemaVersion = 2,
        Status = GlossaryStatus.Approved,
        Translations = new List<GlossaryTranslation> { new() { Language = "de-DE", Value = german } }
    };

    [Fact]
    public async Task History_binds_repeated_actions_from_the_query_and_answers_in_the_6_4_shape()
    {
        var glossaryId = "host-" + Guid.NewGuid().ToString("N");
        await History.InsertManyAsync(new[]
        {
            Entry(glossaryId, GlossaryHistoryActions.Created, 1, null, Snapshot("Arbeitsplatz")),
            Entry(glossaryId, GlossaryHistoryActions.Updated, 2, Snapshot("Arbeitsplatz"), Snapshot("Arbeitsbereich")),
            Entry(glossaryId, GlossaryHistoryActions.Deleted, 3, Snapshot("Arbeitsbereich"), null),
        });
        using var client = api.CreateTenantClient();

        using var request = Request(HttpMethod.Get,
            $"{HistoryPath}?glossaryId={glossaryId}&actions=deleted&Actions=UPDATED&pageSize=5", ApiFactory.TestToken());
        using var response = await client.SendAsync(request);

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        root.GetProperty("totalCount").GetInt64().Should().Be(2);
        root.GetProperty("lastApproval").GetProperty("historyItemId").GetString().Should().NotBeNullOrEmpty("the Created entry set it to approved");
        var items = root.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("action").GetString()).Should().Equal("deleted", "updated");
        var updated = items[1];
        updated.GetProperty("source").GetString().Should().Be("save");
        updated.GetProperty("userName").GetString().Should().Be("System");
        updated.GetProperty("isRestorable").GetBoolean().Should().BeFalse("the term does not exist in this tenant");
        updated.GetProperty("moduleId").ValueKind.Should().Be(JsonValueKind.Null);
        var change = updated.GetProperty("changes").EnumerateArray().Single();
        change.GetProperty("field").GetString().Should().Be("translations.de-DE.value");
        change.GetProperty("before").EnumerateArray().Select(v => v.GetString()).Should().Equal("Arbeitsplatz");
        change.GetProperty("after").EnumerateArray().Select(v => v.GetString()).Should().Equal("Arbeitsbereich");
    }

    [Fact]
    public async Task Example5_an_out_of_range_page_size_is_a_400_with_the_spec_message()
    {
        using var client = api.CreateTenantClient();

        using var request = Request(HttpMethod.Get, $"{HistoryPath}?pageSize=51", ApiFactory.TestToken());
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("isSuccess").GetBoolean().Should().BeFalse();
        json.RootElement.GetProperty("errors").GetProperty("PageSize").GetString()
            .Should().Be("PageSize must be between 1 and 50, and PageNumber 0 or more.");
    }

    [Fact]
    public async Task C11_Restore_without_the_glossary_save_permission_is_forbidden_and_changes_nothing()
    {
        await SeedPermissionAsync(GlossarySave);
        var entry = Entry("host-c11-" + Guid.NewGuid().ToString("N"), GlossaryHistoryActions.Updated, 4, Snapshot("a"), Snapshot("b"));
        await History.InsertOneAsync(entry);
        var before = await History.CountDocumentsAsync(FilterDefinition<GlossaryHistoryEntry>.Empty);
        using var client = api.CreateTenantClient();

        using var request = Request(HttpMethod.Post, RestorePath, api.IssueJwt(),
            new { historyItemId = entry.ItemId, version = 1 });
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await History.CountDocumentsAsync(FilterDefinition<GlossaryHistoryEntry>.Empty)).Should().Be(before);
    }

    [Fact]
    public async Task C5_Restore_with_the_permission_reaches_the_service_and_an_unknown_entry_is_a_404()
    {
        await SeedPermissionAsync(GlossarySave);
        using var client = api.CreateTenantClient();

        using var request = Request(HttpMethod.Post, RestorePath, api.IssueJwt(permissions: [GlossarySave]),
            new { historyItemId = "missing-" + Guid.NewGuid().ToString("N"), version = 1 });
        using var response = await client.SendAsync(request);

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.NotFound, text);
        using var json = JsonDocument.Parse(text);
        json.RootElement.GetProperty("errors").GetProperty("HistoryItemId").GetString().Should().Be("History entry not found.");
    }
}
