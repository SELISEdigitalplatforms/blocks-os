using FluentAssertions;

namespace SecretsMerge.Tests;

public class SecretsMergerTests
{
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Areas(
        params (string Area, (string Key, string? Value)[] Values)[] areas) =>
        areas.ToDictionary(
            a => a.Area,
            a => (IReadOnlyDictionary<string, string?>)a.Values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase));

    private static Resolutions Res(params (string Key, string Choice)[] entries) =>
        new(entries.ToDictionary(e => e.Key, e => e.Choice, StringComparer.OrdinalIgnoreCase), TestReaders);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> TestReaders =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["ChatGptTemperature"] = ["data", "localization"],
        };

    private static KeyReport ReportFor(MergeResult result, string key) => result.Report.Single(r => r.Key == key);

    [Fact]
    public void Key_only_in_data_is_taken_as_Single()
    {
        var result = SecretsMerger.Merge(Areas(("data", [("OnlyData", "x")]), ("os", [("Other", "y")])), Res());

        result.Ok.Should().BeTrue();
        result.Document["OnlyData"].Should().Be("x");
        ReportFor(result, "OnlyData").Status.Should().Be(KeyStatus.Single);
        ReportFor(result, "OnlyData").Areas.Should().Equal("data");
    }

    [Fact]
    public void Equal_key_in_two_areas_is_taken_once_as_Same()
    {
        var result = SecretsMerger.Merge(
            Areas(("os", [("NotificationServiceUrl", "https://n")]), ("monitor", [("NotificationServiceUrl", "https://n")])), Res());

        result.Ok.Should().BeTrue();
        result.Document.Should().ContainSingle(e => e.Key == "NotificationServiceUrl").Which.Value.Should().Be("https://n");
        ReportFor(result, "NotificationServiceUrl").Status.Should().Be(KeyStatus.Same);
        ReportFor(result, "NotificationServiceUrl").Areas.Should().Equal("os", "monitor");
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Temperature() =>
        Areas(("data", [("ChatGptTemperature", "0.7"), ("OnlyData", "x")]), ("localization", [("ChatGptTemperature", "0.2")]));

    [Fact]
    public void Differing_key_without_resolution_is_Unresolved_and_writes_nothing()
    {
        var result = SecretsMerger.Merge(Temperature(), Res());

        result.Ok.Should().BeFalse();
        result.Document.Should().BeEmpty();
        ReportFor(result, "ChatGptTemperature").Status.Should().Be(KeyStatus.Unresolved);
    }

    [Fact]
    public void Per_area_puts_each_value_under_its_area_and_no_top_level_key()
    {
        var result = SecretsMerger.Merge(Temperature(), Res(("ChatGptTemperature", "per-area")));

        result.Ok.Should().BeTrue();
        result.Document["Areas:Data:ChatGptTemperature"].Should().Be("0.7");
        result.Document["Areas:Localization:ChatGptTemperature"].Should().Be("0.2");
        result.Document.Should().NotContainKey("ChatGptTemperature");
        ReportFor(result, "ChatGptTemperature").Status.Should().Be(KeyStatus.PerArea);
    }

    [Fact]
    public void Per_area_is_rejected_for_a_key_not_in_the_readers_file()
    {
        var byArea = Areas(("data", [("Other", "1")]), ("localization", [("Other", "2")]));

        var result = SecretsMerger.Merge(byArea, Res(("Other", "per-area")));

        result.Ok.Should().BeFalse();
        ReportFor(result, "Other").Status.Should().Be(KeyStatus.Unresolved);
    }

    [Fact]
    public void Per_area_is_rejected_when_an_area_holding_the_key_is_not_a_listed_reader()
    {
        var byArea = Areas(("data", [("ChatGptTemperature", "1")]), ("logic", [("ChatGptTemperature", "2")]));

        var result = SecretsMerger.Merge(byArea, Res(("ChatGptTemperature", "per-area")));

        result.Ok.Should().BeFalse();
        ReportFor(result, "ChatGptTemperature").Status.Should().Be(KeyStatus.Unresolved);
    }

    [Fact]
    public void Area_resolution_on_a_prefix_takes_that_areas_value_and_keeps_keys_found_elsewhere()
    {
        var byArea = Areas(
            ("os", [("FrontendRuntime:BLOCKS_API_BASE_URL", "os-url")]),
            ("data", [("FrontendRuntime:BLOCKS_API_BASE_URL", "data-url"), ("FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL", "gql")]));

        var result = SecretsMerger.Merge(byArea, Res(("FrontendRuntime", "os")));

        result.Ok.Should().BeTrue();
        result.Document["FrontendRuntime:BLOCKS_API_BASE_URL"].Should().Be("os-url");
        result.Document["FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL"].Should().Be("gql");
        ReportFor(result, "FrontendRuntime:BLOCKS_API_BASE_URL").Status.Should().Be(KeyStatus.TakenFrom);
        ReportFor(result, "FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL").Status.Should().Be(KeyStatus.Single);
    }

    [Fact]
    public void Longest_prefix_wins()
    {
        var byArea = Areas(
            ("os", [("Csp:a", "os-a"), ("Csp:b", "os-b")]),
            ("monitor", [("Csp:a", "mon-a"), ("Csp:b", "mon-b")]));

        var result = SecretsMerger.Merge(byArea, Res(("Csp", "os"), ("Csp:b", "monitor")));

        result.Document["Csp:a"].Should().Be("os-a");
        result.Document["Csp:b"].Should().Be("mon-b");
    }

    [Fact]
    public void Area_resolution_naming_an_area_without_the_key_is_Unresolved()
    {
        var byArea = Areas(("data", [("K", "1")]), ("monitor", [("K", "2")]));

        var result = SecretsMerger.Merge(byArea, Res(("K", "os")));

        result.Ok.Should().BeFalse();
        ReportFor(result, "K").Status.Should().Be(KeyStatus.Unresolved);
    }

    [Fact]
    public void Manual_leaves_the_keys_out()
    {
        var byArea = Areas(("os", [("Csp:default-src", "a"), ("Kept", "k")]), ("monitor", [("Csp:default-src", "b")]));

        var result = SecretsMerger.Merge(byArea, Res(("Csp", "manual")));

        result.Ok.Should().BeTrue();
        result.Document.Keys.Should().NotContain(k => k.StartsWith("Csp"));
        result.Document["Kept"].Should().Be("k");
        ReportFor(result, "Csp:default-src").Status.Should().Be(KeyStatus.Manual);
    }

    [Theory]
    [InlineData("Salt")]
    [InlineData("RootTenantId")]
    public void Salt_and_RootTenantId_must_match_whatever_the_resolution(string key)
    {
        var byArea = Areas(("os", [(key, "one")]), ("data", [(key, "two")]));

        var result = SecretsMerger.Merge(byArea, Res((key, "os")));

        result.Ok.Should().BeFalse();
        result.Document.Should().BeEmpty();
        ReportFor(result, key).Status.Should().Be(KeyStatus.MustMatch);
    }

    [Fact]
    public void Equal_Salt_is_fine()
    {
        var result = SecretsMerger.Merge(Areas(("os", [("Salt", "s")]), ("data", [("Salt", "s")])), Res());

        result.Ok.Should().BeTrue();
        result.Document["Salt"].Should().Be("s");
    }

    [Fact]
    public void Null_and_missing_values_differ_from_text()
    {
        var byArea = Areas(("os", [("K", null)]), ("data", [("K", "")]));

        SecretsMerger.Merge(byArea, Res()).Ok.Should().BeFalse();
    }

    [Fact]
    public void Resolutions_Load_reads_choices_and_readers_and_rejects_unknown_areas()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(dir, "resolutions.json"), """{ "Csp": "manual", "X": "Data", "Y": "per-area" }""");
        File.WriteAllText(Path.Combine(dir, "per-area-readers.json"), """{ "Y": ["data"], "Z": "logic" }""");

        var resolutions = Resolutions.Load(Path.Combine(dir, "resolutions.json"));

        resolutions.Find("Csp:x")!.Kind.Should().Be(ResolutionKind.Manual);
        resolutions.Find("X")!.Area.Should().Be("data");
        resolutions.Find("Y")!.Kind.Should().Be(ResolutionKind.PerArea);
        resolutions.Find("Nothing").Should().BeNull();
        resolutions.AllowsPerArea("Z", ["logic"]).Should().BeTrue();
        resolutions.AllowsPerArea("Y", ["data", "logic"]).Should().BeFalse();

        File.WriteAllText(Path.Combine(dir, "resolutions.json"), """{ "Bad": "nowhere" }""");
        var act = () => Resolutions.Load(Path.Combine(dir, "resolutions.json"));
        act.Should().Throw<InvalidDataException>().WithMessage("*Bad*");
    }

    /// <summary>
    /// <c>DownloadFilesControllerUrl</c> is read from the root configuration by <c>SftpStorageService</c>, not through an area
    /// view, so it must never be split per area. The check runs on the repository's real per-area-readers.json.
    /// </summary>
    [Fact]
    public void Per_area_is_refused_for_DownloadFilesControllerUrl_in_the_repositorys_readers_file()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tools", "SecretsMerge", "per-area-readers.json")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test runs inside the repository");
        var tempDir = Directory.CreateTempSubdirectory().FullName;
        File.Copy(Path.Combine(dir!.FullName, "tools", "SecretsMerge", "per-area-readers.json"), Path.Combine(tempDir, "per-area-readers.json"));
        File.WriteAllText(Path.Combine(tempDir, "resolutions.json"), """{ "DownloadFilesControllerUrl": "per-area" }""");
        var resolutions = Resolutions.Load(Path.Combine(tempDir, "resolutions.json"));
        var byArea = Areas(
            ("data", [("DownloadFilesControllerUrl", "https://data/api/Files/DownloadFile")]),
            ("logic", [("DownloadFilesControllerUrl", "https://logic/api/Files/DownloadFile")]));

        var result = SecretsMerger.Merge(byArea, resolutions);

        result.Ok.Should().BeFalse();
        ReportFor(result, "DownloadFilesControllerUrl").Status.Should().Be(KeyStatus.Unresolved);
        result.Document.Should().NotContainKey("Areas:Data:DownloadFilesControllerUrl");
    }
}
