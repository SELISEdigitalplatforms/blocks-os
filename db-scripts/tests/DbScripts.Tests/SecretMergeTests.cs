using System.Text.RegularExpressions;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DbScripts.Tests;

/// <summary>
/// The secret document part of seed-root.js: reading the five old documents, merging them, writing the new one. These
/// are the cases of the former C# secret-merge tool's tests (reader, merger, resolutions, per-area readers, must-match keys,
/// flatten and unflatten, the write shape, the output), run against the script.
/// </summary>
[Collection("Mongosh")]
public class SecretMergeTests(MongoshFixture mongo)
{
    private const string Script = "seed-root.js";
    private const string Sentinel = "VALUE-SENTINEL";

    /// <summary>The script with other merge rules (JS object literals) in place of the embedded ones.</summary>
    internal static string WithRules(string text, string? resolutions, string? readers)
    {
        if (resolutions is not null)
        {
            text = ReplaceConstant(text, "RESOLUTIONS", resolutions);
        }

        if (readers is not null)
        {
            text = ReplaceConstant(text, "PER_AREA_READERS", readers);
        }

        return text;
    }

    private static string ReplaceConstant(string text, string name, string value)
    {
        var pattern = new Regex(@"^const " + name + @" = \{.*?\};", RegexOptions.Multiline | RegexOptions.Singleline);
        pattern.IsMatch(text).Should().BeTrue($"seed-root.js declares {name}");
        return pattern.Replace(text, "const " + name + " = " + value + ";", 1);
    }

    private ScriptResult Run(string root, string? resolutions = null, string? readers = null, bool apply = true, bool replace = false)
    {
        var script = resolutions is null && readers is null ? Script : mongo.Variant(Script, t => WithRules(t, resolutions, readers));
        var env = new Dictionary<string, string> { ["SEED_FILE"] = mongo.PutFile("{}") };
        if (replace)
        {
            env["REPLACE_SECRET_DOCUMENT"] = "true";
        }

        return mongo.Run(script, root, env, apply);
    }

    private static BsonDocument Doc(params (string Key, BsonValue Value)[] values)
    {
        var document = new BsonDocument();
        foreach (var (key, value) in values)
        {
            document.Add(key, value);
        }

        return document;
    }

    private static string NewRoot() => MongoshFixture.NewDatabaseName();

    // ---- Merge rules (the former merger cases) ----

    [Fact]
    public void Key_only_in_data_is_taken_as_Single()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("data", Doc(("OnlyData", "x"))), ("os", Doc(("Other", "y"))));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.StoredSecret(mongo.Client, root)["OnlyData"].Should().Be("x");
        ReportLine.For(result, "OnlyData").Status.Should().Be("Single");
        ReportLine.For(result, "OnlyData").Areas.Should().Equal("data");
    }

    [Fact]
    public void Equal_key_in_two_areas_is_taken_once_as_Same()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(("NotificationServiceUrl", "https://n.example.test"))), ("monitor", Doc(("NotificationServiceUrl", "https://n.example.test"))));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.StoredSecret(mongo.Client, root).Should().ContainSingle(e => e.Key == "NotificationServiceUrl").Which.Value.Should().Be("https://n.example.test");
        ReportLine.For(result, "NotificationServiceUrl").Status.Should().Be("Same");
        ReportLine.For(result, "NotificationServiceUrl").Areas.Should().Equal("os", "monitor");
    }

    private void Temperature(string root) => Seed.Sources(mongo.Client, root,
        ("data", Doc(("ChatGptTemperature", "0.7"), ("OnlyData", "x"))), ("localization", Doc(("ChatGptTemperature", "0.2"))));

    [Fact]
    public void Differing_key_without_resolution_is_Unresolved_and_writes_nothing()
    {
        var root = NewRoot();
        Temperature(root);

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
        ReportLine.For(result, "ChatGptTemperature").Status.Should().Be("Unresolved");
        result.Output.Should().Contain("refused").And.Contain("secret document");
    }

    [Fact]
    public void Per_area_puts_each_value_under_its_area_and_no_top_level_key()
    {
        var root = NewRoot();
        Temperature(root);

        var result = Run(root, resolutions: "{ ChatGptTemperature: 'per-area' }");

        result.ExitCode.Should().Be(0, result.Output);
        var stored = Seed.StoredSecret(mongo.Client, root);
        stored["Areas:Data:ChatGptTemperature"].Should().Be("0.7");
        stored["Areas:Localization:ChatGptTemperature"].Should().Be("0.2");
        stored.Should().NotContainKey("ChatGptTemperature");
        ReportLine.For(result, "ChatGptTemperature").Status.Should().Be("PerArea");
    }

    [Fact]
    public void Per_area_is_allowed_for_AiCompletionUrl_by_the_embedded_readers()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("data", Doc(("AiCompletionUrl", "https://d.example.test"))), ("localization", Doc(("AiCompletionUrl", "https://l.example.test"))));

        var result = Run(root, resolutions: "{ AiCompletionUrl: 'per-area' }");

        result.ExitCode.Should().Be(0, result.Output);
        Seed.StoredSecret(mongo.Client, root)["Areas:Localization:AiCompletionUrl"].Should().Be("https://l.example.test");
    }

    [Fact]
    public void Per_area_is_rejected_for_a_key_not_in_the_readers_list()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("data", Doc(("Other", "1"))), ("localization", Doc(("Other", "2"))));

        var result = Run(root, resolutions: "{ Other: 'per-area' }");

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "Other").Status.Should().Be("Unresolved");
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
    }

    [Fact]
    public void Per_area_is_rejected_when_an_area_holding_the_key_is_not_a_listed_reader()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("data", Doc(("ChatGptTemperature", "1"))), ("logic", Doc(("ChatGptTemperature", "2"))));

        var result = Run(root, resolutions: "{ ChatGptTemperature: 'per-area' }");

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "ChatGptTemperature").Status.Should().Be("Unresolved");
    }

    [Fact]
    public void Area_resolution_on_a_prefix_takes_that_areas_value_and_keeps_keys_found_elsewhere()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(("FrontendRuntime", Doc(("BLOCKS_API_BASE_URL", "os-url"))))),
            ("data", Doc(("FrontendRuntime", Doc(("BLOCKS_API_BASE_URL", "data-url"), ("BLOCKS_GRAPHQL_PUBLIC_URL", "gql"))))));

        var result = Run(root, resolutions: "{ FrontendRuntime: 'os' }");

        result.ExitCode.Should().Be(0, result.Output);
        var stored = Seed.StoredSecret(mongo.Client, root);
        stored["FrontendRuntime:BLOCKS_API_BASE_URL"].Should().Be("os-url");
        stored["FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL"].Should().Be("gql");
        ReportLine.For(result, "FrontendRuntime:BLOCKS_API_BASE_URL").Status.Should().Be("TakenFrom");
        ReportLine.For(result, "FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL").Status.Should().Be("Single");
    }

    [Fact]
    public void Shipped_rules_resolve_the_keys_that_differ_between_the_old_documents()
    {
        // The keys whose values differed between the five old documents in dev (fake values here): the console's
        // FrontendRuntime values come from os (one console on the os host), the LMT client secret from os (only os's
        // managed-service code reads it), the notification receiver from localization (only localization reads it).
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(
                ("FrontendRuntime", Doc(("BLOCKS_OIDC_CLIENT_ID", "os-oidc"), ("BLOCKS_API_BASE_URL", "os-api"), ("BLOCKS_CNAME_BASE_URL", "os-cname"))),
                ("AZURE_CLIENT_SECRET_LMT", "os-lmt"))),
            ("data", Doc(
                ("FrontendRuntime", Doc(("BLOCKS_OIDC_CLIENT_ID", "data-oidc"), ("BLOCKS_API_BASE_URL", "data-api"), ("BLOCKS_GRAPHQL_PUBLIC_URL", "gql"))),
                ("AZURE_CLIENT_SECRET_LMT", "data-lmt"),
                ("BlocksAppNotificationReceiver", "data-receiver"))),
            ("localization", Doc(
                ("FrontendRuntime", Doc(("BLOCKS_OIDC_CLIENT_ID", "loc-oidc"))),
                ("BlocksAppNotificationReceiver", "language-import-export"))),
            ("monitor", Doc(("AZURE_CLIENT_SECRET_LMT", "monitor-lmt"))));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        var stored = Seed.StoredSecret(mongo.Client, root);
        stored["FrontendRuntime:BLOCKS_OIDC_CLIENT_ID"].Should().Be("os-oidc");
        stored["FrontendRuntime:BLOCKS_API_BASE_URL"].Should().Be("os-api");
        stored["FrontendRuntime:BLOCKS_CNAME_BASE_URL"].Should().Be("os-cname");
        stored["FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL"].Should().Be("gql", "a key only one document has is kept, whatever the rule");
        stored["AZURE_CLIENT_SECRET_LMT"].Should().Be("os-lmt");
        stored["BlocksAppNotificationReceiver"].Should().Be("language-import-export");
        ReportLine.For(result, "FrontendRuntime:BLOCKS_OIDC_CLIENT_ID").Status.Should().Be("TakenFrom");
        ReportLine.For(result, "AZURE_CLIENT_SECRET_LMT").Status.Should().Be("TakenFrom");
        ReportLine.For(result, "BlocksAppNotificationReceiver").Status.Should().Be("TakenFrom");
        ReportLine.For(result, "FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL").Status.Should().Be("Single");
    }

    [Fact]
    public void Shipped_rules_take_os_for_the_keys_os_and_logic_disagree_on_in_prod()
    {
        // Prod's os and logic documents differ on the Identifier domain suffix and on the third entry of the blocked
        // deployment domains (fake values here): both come from os.
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(
                ("KbtclIdentifier", ".os.example.test"),
                ("BlockedCustomDeploymentDomain", new BsonArray { "a.example.test", "b.example.test", "c.example.test" }))),
            ("logic", Doc(
                ("KbtclIdentifier", ".logic.example.test"),
                ("BlockedCustomDeploymentDomain", new BsonArray { "a.example.test", "b.example.test", "a.example.test" }))));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        var stored = Seed.StoredSecret(mongo.Client, root);
        stored["KbtclIdentifier"].Should().Be(".os.example.test");
        stored["BlockedCustomDeploymentDomain:0"].Should().Be("a.example.test");
        stored["BlockedCustomDeploymentDomain:1"].Should().Be("b.example.test");
        stored["BlockedCustomDeploymentDomain:2"].Should().Be("c.example.test");
        ReportLine.For(result, "KbtclIdentifier").Status.Should().Be("TakenFrom");
        ReportLine.For(result, "BlockedCustomDeploymentDomain:2").Status.Should().Be("TakenFrom");
        ReportLine.For(result, "BlockedCustomDeploymentDomain:0").Status.Should().Be("Same");
    }

    [Fact]
    public void Longest_prefix_wins()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(("Csp", Doc(("a", "os-a"), ("b", "os-b"))))),
            ("monitor", Doc(("Csp", Doc(("a", "mon-a"), ("b", "mon-b"))))));

        var result = Run(root, resolutions: "{ Csp: 'os', 'Csp:b': 'monitor' }");

        result.ExitCode.Should().Be(0, result.Output);
        var stored = Seed.StoredSecret(mongo.Client, root);
        stored["Csp:a"].Should().Be("os-a");
        stored["Csp:b"].Should().Be("mon-b");
    }

    [Fact]
    public void Area_resolution_naming_an_area_without_the_key_is_Unresolved()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("data", Doc(("K", "1"))), ("monitor", Doc(("K", "2"))));

        var result = Run(root, resolutions: "{ K: 'os' }");

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "K").Status.Should().Be("Unresolved");
    }

    [Fact]
    public void Manual_leaves_the_keys_out()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(("Csp", Doc(("default-src", "a"))), ("Kept", "k"))), ("monitor", Doc(("Csp", Doc(("default-src", "b"))))));

        var result = Run(root, resolutions: "{ Csp: 'manual' }");

        result.ExitCode.Should().Be(0, result.Output);
        var stored = Seed.StoredSecret(mongo.Client, root);
        stored.Keys.Should().NotContain(k => k.StartsWith("Csp", StringComparison.Ordinal));
        stored["Kept"].Should().Be("k");
        ReportLine.For(result, "Csp:default-src").Status.Should().Be("Manual");
        result.Output.Should().Contain("Csp:default-src  [manual: add the agreed value by hand]");
    }

    [Theory]
    [InlineData("Salt")]
    [InlineData("RootTenantId")]
    public void Salt_and_RootTenantId_must_match_whatever_the_resolution(string key)
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc((key, "one"))), ("data", Doc((key, "two"))));

        var result = Run(root, resolutions: "{ " + key + ": 'os' }");

        result.ExitCode.Should().Be(1);
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
        ReportLine.For(result, key).Status.Should().Be("MustMatch");
    }

    [Fact]
    public void A_sub_key_of_Salt_must_match_too()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("Salt", Doc(("Part", "one"))))), ("data", Doc(("Salt", Doc(("Part", "two"))))));

        var result = Run(root, resolutions: "{ Salt: 'os' }");

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "Salt:Part").Status.Should().Be("MustMatch");
    }

    [Fact]
    public void Equal_Salt_is_fine()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("Salt", "s"))), ("data", Doc(("Salt", "s"))));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.StoredSecret(mongo.Client, root)["Salt"].Should().Be("s");
    }

    [Fact]
    public void Null_and_missing_values_differ_from_text()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("K", BsonNull.Value))), ("data", Doc(("K", ""))));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "K").Status.Should().Be("Unresolved");
    }

    [Fact]
    public void Key_names_are_compared_ignoring_case()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("NotificationServiceUrl", "n"))), ("monitor", Doc(("notificationserviceurl", "n"))));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        ReportLine.For(result, "NotificationServiceUrl").Status.Should().Be("Same");
        Seed.Collection(mongo.Client, root, "KeyValueStores").Find(new BsonDocument("Key", Seed.SecretKey)).Single()["Value"].AsBsonDocument
            .Names.Should().Equal("NotificationServiceUrl");
    }

    [Fact]
    public void Resolutions_are_read_by_prefix_with_areas_ignoring_case_and_readers_as_a_name_or_a_list()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(("Csp", Doc(("x", "a"))))),
            ("monitor", Doc(("Csp", Doc(("x", "b"))))),
            ("data", Doc(("X", "1"), ("Y", "1"), ("Z", "1"))),
            ("logic", Doc(("X", "2"), ("Z", "2"))),
            ("localization", Doc(("Y", "2"))));

        var result = Run(root, resolutions: "{ Csp: 'manual', X: 'Data', Y: 'per-area', Z: 'per-area' }", readers: "{ Y: ['data'], Z: 'logic' }");

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "Csp:x").Status.Should().Be("Manual");
        ReportLine.For(result, "X").Status.Should().Be("TakenFrom");
        ReportLine.For(result, "Y").Status.Should().Be("Unresolved", "localization holds Y but is not a listed reader");
        ReportLine.For(result, "Z").Status.Should().Be("Unresolved", "data holds Z but only logic is listed");
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
    }

    [Theory]
    [InlineData("{ Bad: 'nowhere' }", null, "Bad")]
    [InlineData(null, "{ Z: ['nowhere'] }", "nowhere")]
    public void An_unknown_resolution_or_reader_area_stops_the_run_naming_it(string? resolutions, string? readers, string named)
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("A", "a"))));
        var before = Seed.Dump(mongo.Client, root);

        var result = Run(root, resolutions, readers);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("ERROR").And.Contain(named);
        Seed.Dump(mongo.Client, root).Should().Be(before);
    }

    /// <summary>
    /// <c>DownloadFilesControllerUrl</c> is read from the root configuration by <c>SftpStorageService</c>, not through an area
    /// view, so it must never be split per area. The check runs on the script's embedded readers.
    /// </summary>
    [Fact]
    public void Per_area_is_refused_for_DownloadFilesControllerUrl_by_the_embedded_readers()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("data", Doc(("DownloadFilesControllerUrl", "https://data.example.test/api/Files/DownloadFile"))),
            ("logic", Doc(("DownloadFilesControllerUrl", "https://logic.example.test/api/Files/DownloadFile"))));

        var result = Run(root, resolutions: "{ DownloadFilesControllerUrl: 'per-area' }");

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "DownloadFilesControllerUrl").Status.Should().Be("Unresolved");
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
    }

    [Fact]
    public void A_key_that_holds_a_value_in_one_document_and_sub_keys_in_another_is_Unresolved()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("Csp", "scalar"))), ("monitor", Doc(("Csp", Doc(("a", "child"))))));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        ReportLine.For(result, "Csp").Status.Should().Be("Unresolved");
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
    }

    // ---- Reading the old documents (the former reader cases) ----

    private static readonly BsonDocument Mixed = new()
    {
        { "Plain", "text" },
        { "Number", 42 },
        { "Flag", true },
        { "Nothing", BsonNull.Value },
        { "Nested", new BsonDocument { { "A", "a" }, { "Deep", new BsonDocument { { "B", 1.5 } } } } },
        { "List", new BsonArray { "zero", "one", new BsonDocument { { "Inner", "two" } } } },
    };

    [Fact]
    public void KeyValueStores_wins_over_Secrets()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("From", "kv"))));
        Seed.Source(mongo.Client, root, "os", Doc(("From", "secrets"), ("Extra", "x")), inSecrets: true);

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.StoredSecret(mongo.Client, root).Should().BeEquivalentTo(new Dictionary<string, string?> { ["From"] = "kv" });
    }

    [Fact]
    public void Only_in_Secrets_reads_KeyPairs_and_a_Secrets_document_without_KeyPairs_is_empty()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root);
        Seed.Collection(mongo.Client, root, "KeyValueStores").DeleteMany(new BsonDocument("Key", new BsonDocument("$in", new BsonArray { "blocks-secret-data", "blocks-secret-monitor" })));
        Seed.Source(mongo.Client, root, "data", Doc(("From", "secrets")), inSecrets: true);
        Seed.Collection(mongo.Client, root, "Secrets").InsertOne(new BsonDocument("SecretKey", "blocks-secret-monitor"));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.StoredSecret(mongo.Client, root).Should().BeEquivalentTo(new Dictionary<string, string?> { ["From"] = "secrets" });
    }

    [Fact]
    public void In_neither_is_refused_naming_the_key()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("A", Sentinel))));
        Seed.Collection(mongo.Client, root, "KeyValueStores").DeleteOne(new BsonDocument("Key", "blocks-secret-logic"));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("refused").And.Contain("blocks-secret-logic").And.NotContain(Sentinel);
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
    }

    [Fact]
    public void A_KeyValueStores_Value_that_is_not_a_document_is_refused_naming_the_key()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root);
        Seed.Collection(mongo.Client, root, "KeyValueStores").UpdateOne(new BsonDocument("Key", "blocks-secret-os"), new BsonDocument("$set", new BsonDocument("Value", Sentinel)));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("blocks-secret-os").And.Contain("must hold a document Value").And.NotContain(Sentinel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Flattening_equals_Genesis_for_a_KeyValueStores_or_Secrets_document(bool inSecrets)
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root);
        Seed.Collection(mongo.Client, root, "KeyValueStores").DeleteOne(new BsonDocument("Key", "blocks-secret-localization"));
        Seed.Source(mongo.Client, root, "localization", Mixed, inSecrets);

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        var genesisOfSource = Seed.Genesis(mongo, root, "blocks-secret-localization");
        Seed.StoredSecret(mongo.Client, root).Should().BeEquivalentTo(genesisOfSource);
        Seed.Genesis(mongo, root, Seed.SecretKey).Should().BeEquivalentTo(genesisOfSource);
        Seed.StoredSecret(mongo.Client, root)["List:2:Inner"].Should().Be("two");
    }

    [Fact]
    public void Other_value_types_are_written_in_the_string_form_the_dotnet_driver_gives()
    {
        var root = NewRoot();
        var values = new BsonDocument
        {
            { "Int64", 9_007_199_254_740_993L },
            { "NegativeInt", -7 },
            { "WholeDouble", 2.0 },
            { "Fraction", 123.456 },
            { "Big", 1e20 },
            { "Bigger", 1.2345e15 },
            { "Small", 0.0001 },
            { "Smaller", 0.00001 },
            { "Tiny", 1e-7 },
            { "Tenth", 0.1 },
            { "Negative", -1.5 },
            { "Zero", 0.0 },
            { "SixteenDigits", 2.5e16 },
            { "SeventeenDigits", 1e17 },
            { "False", false },
            { "Date", new BsonDateTime(new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc)) },
            { "WholeSecondDate", new BsonDateTime(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)) },
            { "Id", new ObjectId("0123456789abcdef01234567") },
            { "Decimal", new BsonDecimal128(Decimal128.Parse("1.10")) },
        };
        Seed.Sources(mongo.Client, root, ("monitor", values));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.StoredSecret(mongo.Client, root).Should().BeEquivalentTo(Flat.Of(values));
    }

    [Fact]
    public void The_sources_are_the_five_old_documents_in_area_order()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root,
            ("os", Doc(("Shared", "v"), ("FromOs", "1"))),
            ("data", Doc(("Shared", "v"), ("FromData", "1"))),
            ("logic", Doc(("Shared", "v"), ("FromLogic", "1"))),
            ("localization", Doc(("Shared", "v"), ("FromLocalization", "1"))),
            ("monitor", Doc(("Shared", "v"), ("FromMonitor", "1"))));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        ReportLine.For(result, "Shared").Areas.Should().Equal("os", "data", "logic", "localization", "monitor");
        ReportLine.For(result, "FromLocalization").Areas.Should().Equal("localization");
        ReportLine.For(result, "FromMonitor").Areas.Should().Equal("monitor");
    }

    // ---- Writing (the former writer cases) ----

    private static readonly Dictionary<string, string?> Written = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Plain"] = "text",
        ["Nested:A"] = "a",
        ["Nested:Deep:B"] = "1.5",
        ["List:0"] = "zero",
        ["List:1"] = "one",
        ["List:2:Inner"] = "two",
        ["Areas:Data:ChatGptTemperature"] = "0.7",
        ["Areas:Localization:ChatGptTemperature"] = "0.2",
        ["Nothing"] = null,
    };

    private void WrittenSources(string root) => Seed.Sources(mongo.Client, root,
        ("os", new BsonDocument
        {
            { "Plain", "text" },
            { "Nothing", BsonNull.Value },
            { "Nested", new BsonDocument { { "A", "a" }, { "Deep", new BsonDocument { { "B", 1.5 } } } } },
            { "List", new BsonArray { "zero", "one", new BsonDocument { { "Inner", "two" } } } },
        }),
        ("data", Doc(("ChatGptTemperature", "0.7"))),
        ("localization", Doc(("ChatGptTemperature", "0.2"))));

    [Fact]
    public void Written_document_loads_through_Genesis_with_exactly_the_merged_keys()
    {
        var root = NewRoot();
        WrittenSources(root);

        var result = Run(root, resolutions: "{ ChatGptTemperature: 'per-area' }");

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Genesis(mongo, root, Seed.SecretKey).Should().BeEquivalentTo(Written);
    }

    [Fact]
    public void The_entry_has_the_key_value_store_shape_and_numeric_children_are_stored_as_an_array()
    {
        var root = NewRoot();
        WrittenSources(root);

        Run(root, resolutions: "{ ChatGptTemperature: 'per-area' }").ExitCode.Should().Be(0);

        var stored = Seed.SecretEntry(mongo.Client, root)!;
        stored.Names.Should().BeEquivalentTo("_id", "CreatedDate", "LastUpdatedDate", "CreatedBy", "LastUpdatedBy", "OrganizationId", "Tags", "Key", "Value");
        stored["_id"].BsonType.Should().Be(BsonType.String);
        stored["CreatedDate"].BsonType.Should().Be(BsonType.DateTime);
        stored["LastUpdatedDate"].BsonType.Should().Be(BsonType.DateTime);
        stored["OrganizationId"].AsString.Should().Be("default");
        stored["Tags"].AsBsonArray.Should().BeEmpty();
        stored["Value"]["List"].BsonType.Should().Be(BsonType.Array);
        stored["Value"]["List"].AsBsonArray.Should().HaveCount(3);
        stored["Value"]["Nested"].BsonType.Should().Be(BsonType.Document);
        stored["Value"]["Nested"]["Deep"]["B"].Should().Be(new BsonString("1.5"));
        stored["Value"]["Nothing"].IsBsonNull.Should().BeTrue();
    }

    [Fact]
    public void An_existing_document_is_left_unchanged_and_its_drift_is_named_by_key()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("A", Sentinel + "-a"), ("B", Sentinel + "-b"))));
        Run(root).ExitCode.Should().Be(0);
        var before = Seed.SecretEntry(mongo.Client, root);
        Seed.Sources(mongo.Client, root, ("os", Doc(("A", Sentinel + "-changed"), ("B", Sentinel + "-b"), ("C", Sentinel + "-c"))));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("drift      A").And.Contain("missing    C").And.NotContain("drift      B").And.Contain("REPLACE_SECRET_DOCUMENT");
        result.Output.Should().NotContain(Sentinel);
        Seed.SecretEntry(mongo.Client, root)!.ToJson().Should().Be(before!.ToJson());
    }

    [Fact]
    public void REPLACE_SECRET_DOCUMENT_replaces_the_value_and_keeps_one_document_its_id_and_creation_date()
    {
        var root = NewRoot();
        Seed.Sources(mongo.Client, root, ("os", Doc(("A", "a"))));
        Run(root).ExitCode.Should().Be(0);
        var first = Seed.SecretEntry(mongo.Client, root)!;
        Seed.Sources(mongo.Client, root, ("os", Doc(("Other", "x"))));

        var dryRun = Run(root, apply: false, replace: true);
        dryRun.Output.Should().Contain("would replace");
        Seed.SecretEntry(mongo.Client, root)!.ToJson().Should().Be(first.ToJson());

        var result = Run(root, replace: true);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("replaced");
        Seed.Genesis(mongo, root, Seed.SecretKey).Should().BeEquivalentTo(new Dictionary<string, string?> { ["Other"] = "x" });
        Seed.Collection(mongo.Client, root, "KeyValueStores").CountDocuments(new BsonDocument("Key", Seed.SecretKey)).Should().Be(1);
        var replaced = Seed.SecretEntry(mongo.Client, root)!;
        replaced["_id"].Should().Be(first["_id"]);
        replaced["CreatedDate"].Should().Be(first["CreatedDate"]);
    }

    // ---- Output (the former output cases) ----

    private void SeedAll(string root, string temperatureData = Sentinel + "-0.7")
    {
        Seed.Source(mongo.Client, root, "os", Doc(("Salt", Sentinel + "-salt"), ("NotificationServiceUrl", Sentinel + "-n"), ("Csp", Doc(("default-src", Sentinel + "-csp-os")))), inSecrets: true);
        Seed.Source(mongo.Client, root, "data", Doc(("Salt", Sentinel + "-salt"), ("ChatGptTemperature", temperatureData), ("OnlyData", Sentinel + "-d")), inSecrets: true);
        Seed.Source(mongo.Client, root, "logic", Doc(("OnlyLogic", Sentinel + "-l")), inSecrets: true);
        Seed.Source(mongo.Client, root, "localization", Doc(("ChatGptTemperature", Sentinel + "-0.2"), ("Salt", Sentinel + "-salt")));
        Seed.Source(mongo.Client, root, "monitor", Doc(("NotificationServiceUrl", Sentinel + "-n"), ("Csp", Doc(("default-src", Sentinel + "-csp-mon")))), inSecrets: true);
    }

    private const string OutputRules = "{ ChatGptTemperature: 'per-area', Csp: 'manual' }";

    private void AddAgreedCsp(string root) => Seed.Collection(mongo.Client, root, "KeyValueStores").UpdateOne(
        new BsonDocument("Key", Seed.SecretKey),
        new BsonDocument("$set", new BsonDocument("Value.Csp", new BsonDocument("default-src", Sentinel + "-agreed"))));

    [Fact]
    public void Dry_run_apply_and_a_second_run_never_print_a_value()
    {
        var root = NewRoot();
        SeedAll(root);

        var dryRun = Run(root, resolutions: OutputRules, apply: false);
        Seed.SecretEntry(mongo.Client, root).Should().BeNull("a dry run writes nothing");
        var apply = Run(root, resolutions: OutputRules);
        var second = Run(root, resolutions: OutputRules);

        dryRun.ExitCode.Should().Be(0, dryRun.Output);
        apply.ExitCode.Should().Be(0, apply.Output);
        second.ExitCode.Should().Be(1, "the manual Csp key is not in the new document yet");
        foreach (var output in new[] { dryRun, apply, second })
        {
            output.Output.Should().NotContain(Sentinel);
        }

        dryRun.Output.Should().Contain("would add").And.Contain(Seed.SecretKey);
        ReportLine.For(dryRun, "ChatGptTemperature").Status.Should().Be("PerArea");
        apply.Output.Should().Contain("added            secret document");
    }

    [Fact]
    public void Unresolved_keys_exit_1_and_nothing_is_printed_or_written()
    {
        var root = NewRoot();
        SeedAll(root);

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("ChatGptTemperature").And.Contain("Unresolved").And.NotContain(Sentinel);
        Seed.SecretEntry(mongo.Client, root).Should().BeNull();
    }

    [Fact]
    public void A_key_whose_source_value_changed_is_named_as_drift()
    {
        var root = NewRoot();
        SeedAll(root);
        Run(root, resolutions: OutputRules).ExitCode.Should().Be(0);
        AddAgreedCsp(root);
        SeedAll(root, temperatureData: Sentinel + "-changed");

        var result = Run(root, resolutions: OutputRules);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("drift      Areas:Data:ChatGptTemperature").And.NotContain(Sentinel);
    }

    [Fact]
    public void A_manual_key_missing_from_the_new_document_is_named()
    {
        var root = NewRoot();
        SeedAll(root);
        Run(root, resolutions: OutputRules).ExitCode.Should().Be(0);

        var result = Run(root, resolutions: OutputRules);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("missing    Csp:default-src  [manual: add the agreed value]").And.NotContain(Sentinel);
    }

    [Fact]
    public void Once_the_manual_key_is_added_the_document_is_already_there()
    {
        var root = NewRoot();
        SeedAll(root);
        Run(root, resolutions: OutputRules).ExitCode.Should().Be(0);
        AddAgreedCsp(root);

        var result = Run(root, resolutions: OutputRules);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().NotContain("missing").And.Contain("already there    secret document");
    }

    [Fact]
    public void Replace_keeps_manually_added_keys()
    {
        var root = NewRoot();
        SeedAll(root);
        Run(root, resolutions: OutputRules).ExitCode.Should().Be(0);
        AddAgreedCsp(root);
        SeedAll(root, temperatureData: Sentinel + "-changed");

        Run(root, resolutions: OutputRules).ExitCode.Should().Be(1);
        var replace = Run(root, resolutions: OutputRules, replace: true);

        replace.ExitCode.Should().Be(0, replace.Output);
        replace.Output.Should().Contain("kept       Csp:default-src  [manual]").And.NotContain(Sentinel);
        Run(root, resolutions: OutputRules).ExitCode.Should().Be(0);
        Seed.StoredSecret(mongo.Client, root)["Csp:default-src"].Should().Be(Sentinel + "-agreed");
        Seed.StoredSecret(mongo.Client, root)["Areas:Data:ChatGptTemperature"].Should().Be(Sentinel + "-changed");
    }

    [Theory]
    [InlineData("ROOT_MONGO_URI")]
    [InlineData("SEED_FILE")]
    public void A_missing_setting_exits_1_naming_it(string name)
    {
        var env = new Dictionary<string, string> { ["SEED_FILE"] = mongo.PutFile("{}"), [name] = string.Empty };

        var result = mongo.Run(Script, NewRoot(), env, apply: false);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain(name);
    }

    [Fact]
    public void A_missing_source_document_exits_1_naming_its_key_without_a_value()
    {
        var root = NewRoot();
        Seed.Source(mongo.Client, root, "os", Doc(("A", Sentinel)));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("blocks-secret-data").And.NotContain(Sentinel);
    }
}
