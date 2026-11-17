using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EnvSetup.Tests;

[Collection("Mongosh")]
public class AllowedApisTwinsTests(MongoshFixture mongo)
{
    private const string Script = "allowlist-twins.js";

    [Fact]
    public void Adds_the_area_twin_of_every_old_path_and_keeps_the_old_entries()
    {
        var root = MongoshFixture.NewDatabaseName();
        string[] old =
        [
            "/api/Project/Create",       // os
            "/api/Log/GetLogs",        // os
            "/api/Key/Gets",           // localization only
            "/api/gateway",            // data
            "/api/Workflow/Get",       // logic
            "/api/Workflow/Webhook/{workflowId}/{webhookId}", // a template path with parameters, logic
        ];
        Seed.AllowList(mongo.Client, root, old);

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        var allowed = Seed.AllowedApis(mongo.Client, root);
        allowed.Should().Contain(old, "old entries stay for rollback");
        allowed.Should().Contain(
        [
            "/api/os/Project/Create",
            "/api/os/Log/GetLogs",
            "/api/localization/Key/Gets",
            "/api/data/gateway",
            "/api/logic/Workflow/Get",
            "/api/logic/Workflow/Webhook/{workflowId}/{webhookId}",
        ]);
        allowed.Should().HaveCount(old.Length * 2);
        result.Output.Should().Contain("added 6");
    }

    [Fact]
    public void Running_it_twice_leaves_the_same_data()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "/api/Project/Create", "/api/Log/GetLogs");

        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var first = Seed.Dump(mongo.Client, root);
        var second = mongo.Run(Script, root);

        second.ExitCode.Should().Be(0, second.Output);
        Seed.Dump(mongo.Client, root).Should().Be(first);
        second.Output.Should().Contain("added 0");
    }

    [Fact]
    public void A_twin_already_there_is_not_added_again_and_new_style_paths_are_left_alone()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "/api/Project/Create", "/api/os/Project/Create", "/api/data/gateway");

        mongo.Run(Script, root).ExitCode.Should().Be(0);

        Seed.AllowedApis(mongo.Client, root).Should().BeEquivalentTo("/api/Project/Create", "/api/os/Project/Create", "/api/data/gateway");
    }

    [Fact]
    public void A_path_with_no_owner_or_several_other_owners_is_reported_and_the_rest_is_still_added()
    {
        var root = MongoshFixture.NewDatabaseName();
        // api/Health/Ping/{itemId} is in logic and monitor, and not in os: no single owner.
        Seed.AllowList(mongo.Client, root, "/api/Project/Create", "/api/Nope/Nothing", "/api/Health/Ping/{itemId}", "/ping");

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("/api/Nope/Nothing").And.Contain("/api/Health/Ping/{itemId}");
        var allowed = Seed.AllowedApis(mongo.Client, root);
        allowed.Should().Contain("/api/os/Project/Create");
        allowed.Should().Contain("/ping").And.NotContain(p => p.Contains("/api/os/Nope") || p.Contains("/api/logic/Health"));
    }

    [Fact]
    public void A_missing_allow_list_document_fails_and_creates_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("IdentityConfigurations");
        mongo.Client.GetDatabase(root).ListCollectionNames().ToList().Should().BeEmpty();
    }

    [Fact]
    public void Only_the_first_identity_configuration_document_is_changed_as_Genesis_reads_only_that_one()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "/api/Project/Create");
        Seed.AllowList(mongo.Client, root, "/api/Log/GetLogs");

        mongo.Run(Script, root).ExitCode.Should().Be(0);

        var docs = Seed.Collection(mongo.Client, root, "IdentityConfigurations").Find(FilterDefinition<BsonDocument>.Empty).ToList();
        docs.Count(d => d["AllowedApis"].AsBsonArray.Count == 2).Should().Be(1);
    }
}
