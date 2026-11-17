using Blocks.Hosting.Routing;

namespace Api.Tests.Routing;

/// <summary>
/// Old os-host paths and the area the Api must send each to (<see cref="LegacyOsTests"/>). The old console calls
/// other services through the os host with plain <c>/api/&lt;path&gt;</c> URLs; once an area folds in, its branch adds
/// rows for the paths the console calls that way, for example:
/// <code>
/// { "GET", "/api/Key/Gets", Areas.Localization },
/// { "POST", "/api/Module/Gets", Areas.Localization },
/// </code>
/// Use the method the console sends: the match is per HTTP method. A path no single non-os area serves goes to os.
/// </summary>
public static class LegacyAreaRoutes
{
    public static TheoryData<string, string, string> Rows { get; } = new()
    {
        // os
        { "GET", "/api/Version", Areas.Os },
        { "GET", "/api/version", Areas.Os },
        { "GET", "/api/captcha/get/42", Areas.Os },
        { "DELETE", "/api/captcha/delete/42", Areas.Os },
        { "POST", "/api/Actions/Update", Areas.Os },
        // No area serves these: os, so they 404 as on the old os host.
        { "GET", "/api/NoSuchController/NoSuchAction", Areas.Os },
        // localization: the old os console calls these through the os host (the methods the localization controllers declare).
        { "POST", "/api/Key/Gets", Areas.Localization },
        { "GET", "/api/Module/Gets", Areas.Localization },
        { "GET", "/api/Language/Gets", Areas.Localization },
        { "GET", "/api/Key/GetUilmFile", Areas.Localization },
        { "GET", "/api/Config/GetWebHookForCurrentTenant", Areas.Localization },
        // A GET where only POST exists in localization, and no os endpoint: still os (404/405 as on the old os host).
        { "GET", "/api/Key/Gets", Areas.Os },
        // data and monitor (every legacy route of theirs is checked in LegacyRouteCoverageTests; these are examples).
        { "GET", "/api/data-validations", Areas.Data },
        { "POST", "/api/data-access/policy/create", Areas.Data },
        { "GET", "/api/Health/Ping/42", Areas.Monitor },
        { "POST", "/api/Health/SaveHealth", Areas.Monitor },
        // monitor's old MonitorController: its first segment is also the area's name.
        { "GET", "/api/Monitor/GetMonitorList", Areas.Monitor },
        // The heartbeat ping is GET only: another method stays on os.
        { "POST", "/api/Health/Ping/42", Areas.Os },
    };
}
