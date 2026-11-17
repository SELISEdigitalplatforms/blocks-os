using System.Text.Json;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EnvSetup.Tests;

[Collection("Mongosh")]
public class AllowedApisTwinsTests(MongoshFixture mongo)
{
    private const string Script = "allowlist-twins.js";

    private static List<JsonElement> Changes(ScriptResult result)
        => result.Output.Split('\n')
            .Where(l => l.StartsWith("CHANGE ", StringComparison.Ordinal))
            .Select(l => JsonDocument.Parse(l["CHANGE ".Length..]).RootElement.Clone())
            .ToList();

    [Fact]
    public void Entries_without_a_leading_slash_gain_twins_that_Genesis_matches()
    {
        var root = MongoshFixture.NewDatabaseName();
        string[] old =
        [
            "api/Project/Create",   // os
            "api/Log/GetLogs",      // os
            "api/Key/Gets",         // localization only
            "api/gateway",          // data
            "api/Workflow/Get",     // logic
            "api/Workflow/Webhook/{workflowId}/{webhookId}", // a template path with parameters, logic
        ];
        Seed.AllowList(mongo.Client, root, old);

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        var allowed = Seed.AllowedApis(mongo.Client, root);
        allowed.Should().Contain(old, "old entries stay for rollback");
        allowed.Should().Contain(
        [
            "api/os/Project/Create",
            "api/os/Log/GetLogs",
            "api/localization/Key/Gets",
            "api/data/gateway",
            "api/logic/Workflow/Get",
            "api/logic/Workflow/Webhook/{workflowId}/{webhookId}",
        ]);
        // Genesis: the request path trimmed of '/', looked up in the stored strings, ignoring case.
        Seed.GenesisAllows(allowed, "/api/os/Project/Create").Should().BeTrue();
        Seed.GenesisAllows(allowed, "/API/OS/project/create/").Should().BeTrue();
        Seed.GenesisAllows(allowed, "/api/data/gateway").Should().BeTrue();
        Seed.GenesisAllows(allowed, "/api/Project/Create").Should().BeTrue("the old entry still matches the old path");
        allowed.Should().HaveCount(old.Length * 2);
        result.Output.Should().Contain("added 6");
    }

    [Fact]
    public void A_twin_is_written_in_the_form_of_its_source_leading_and_trailing_slash_kept()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "/api/Project/Create", "api/Log/GetLogs/", "/api/gateway/");

        mongo.Run(Script, root).ExitCode.Should().Be(0);

        Seed.AllowedApis(mongo.Client, root).Should().BeEquivalentTo(
            "/api/Project/Create", "/api/os/Project/Create",
            "api/Log/GetLogs/", "api/os/Log/GetLogs/",
            "/api/gateway/", "/api/data/gateway/");
    }

    [Fact]
    public void A_twin_already_present_in_another_form_is_not_added_and_area_paths_are_left_alone()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create", "/API/os/project/create/", "api/data/gateway");

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.AllowedApis(mongo.Client, root).Should().BeEquivalentTo("api/Project/Create", "/API/os/project/create/", "api/data/gateway");
        result.Output.Should().Contain("added 0");
    }

    [Fact]
    public void Running_it_twice_leaves_the_same_data()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create", "api/Log/GetLogs");

        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var first = Seed.Dump(mongo.Client, root);
        var second = mongo.Run(Script, root);

        second.ExitCode.Should().Be(0, second.Output);
        Seed.Dump(mongo.Client, root).Should().Be(first);
        second.Output.Should().Contain("added 0");
    }

    [Fact]
    public void Every_area_that_owns_a_path_gets_a_twin_so_no_owner_is_left_out()
    {
        var root = MongoshFixture.NewDatabaseName();
        // api/Health/Ping/{itemId}: logic and monitor. api/Mail/Gets: os and logic.
        Seed.AllowList(mongo.Client, root, "api/Health/Ping/{itemId}", "api/Mail/Gets");

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.AllowedApis(mongo.Client, root).Should().BeEquivalentTo(
            "api/Health/Ping/{itemId}", "api/logic/Health/Ping/{itemId}", "api/monitor/Health/Ping/{itemId}",
            "api/Mail/Gets", "api/os/Mail/Gets", "api/logic/Mail/Gets");
    }

    [Fact]
    public void A_path_nobody_owns_is_reported_with_exit_1_and_the_other_twins_are_still_added()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create", "api/Nope/Nothing", "ping");

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("api/Nope/Nothing");
        var allowed = Seed.AllowedApis(mongo.Client, root);
        allowed.Should().Contain("api/os/Project/Create");
        allowed.Should().Contain("ping").And.NotContain(p => p.Contains("Nope/Nothing") && p != "api/Nope/Nothing");
    }

    [Fact]
    public void Every_change_is_printed_as_a_record_a_reverse_script_can_read()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create");
        var id = Seed.Collection(mongo.Client, root, "IdentityConfigurations").Find(FilterDefinition<BsonDocument>.Empty).First()["_id"].AsString;

        var result = mongo.Run(Script, root);

        var change = Changes(result).Should().ContainSingle().Subject;
        change.GetProperty("action").GetString().Should().Be("allowlist-twin-added");
        change.GetProperty("collection").GetString().Should().Be("IdentityConfigurations");
        change.GetProperty("docId").GetString().Should().Be(id);
        change.GetProperty("twin").GetString().Should().Be("api/os/Project/Create");
        change.GetProperty("applied").GetBoolean().Should().BeTrue();
        result.Output.Should().Contain(id, "the document that is changed is named");
    }

    [Fact]
    public void Without_APPLY_it_is_a_dry_run_that_writes_nothing_and_says_what_it_would_add()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create", "api/Log/GetLogs");
        var before = Seed.Dump(mongo.Client, root);

        var result = mongo.Run(Script, root, apply: false);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, root).Should().Be(before);
        var changes = Changes(result);
        changes.Should().HaveCount(2).And.OnlyContain(c => !c.GetProperty("applied").GetBoolean());
        result.Output.Should().Contain("dry run");
    }

    [Fact]
    public void A_wrong_or_missing_EXPECTED_DB_refuses_to_write()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create");
        var before = Seed.Dump(mongo.Client, root);

        var wrong = mongo.Run(Script, root, expectedDb: "some_other_db");
        var missing = mongo.Run(Script, root, expectedDb: string.Empty);

        wrong.ExitCode.Should().Be(1);
        wrong.Output.Should().Contain("EXPECTED_DB");
        missing.ExitCode.Should().Be(1);
        missing.Output.Should().Contain("EXPECTED_DB");
        Seed.Dump(mongo.Client, root).Should().Be(before);
    }

    [Fact]
    public void Anything_but_exactly_one_identity_configuration_document_fails_and_changes_nothing()
    {
        var none = MongoshFixture.NewDatabaseName();
        var two = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, two, "api/Project/Create");
        Seed.AllowList(mongo.Client, two, "api/Log/GetLogs");
        var before = Seed.Dump(mongo.Client, two);

        var noneResult = mongo.Run(Script, none);
        var twoResult = mongo.Run(Script, two);

        noneResult.ExitCode.Should().Be(1);
        noneResult.Output.Should().Contain("IdentityConfigurations");
        mongo.Client.GetDatabase(none).ListCollectionNames().ToList().Should().BeEmpty();
        twoResult.ExitCode.Should().Be(1);
        twoResult.Output.Should().Contain("exactly one");
        Seed.Dump(mongo.Client, two).Should().Be(before);
    }
}
