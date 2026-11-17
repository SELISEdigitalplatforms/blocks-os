namespace AliasTable;

public static class IngressSettingsSummary
{
    /// <summary>Data uploads need at least this many bytes on the os host (design §7.4; 101 MiB).</summary>
    public const long DataUploadBodyBytes = 105_906_176;

    /// <summary>The largest limit of each kind over the hosts (the os host must allow what any old host allowed).</summary>
    public static IngressSettings Largest(IEnumerable<IngressSettings?> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        var present = all.Where(s => s is not null).Select(s => s!).ToList();
        return new IngressSettings(
            present.Select(s => s.ProxyBodySizeBytes).Max(),
            present.Select(s => s.ReadTimeoutSeconds).Max(),
            present.Select(s => s.SendTimeoutSeconds).Max(),
            present.Select(s => s.ConnectTimeoutSeconds).Max(),
            present.Any(s => s.ProxyBufferingOff == true) ? true : null,
            present.Any(s => s.WebSocketServices));
    }

    /// <summary>The settings with what the merged Api needs on the os host whatever the old ingresses said.</summary>
    public static IngressSettings WithRequiredFloor(IngressSettings largest)
    {
        ArgumentNullException.ThrowIfNull(largest);
        return largest with
        {
            ProxyBodySizeBytes = Math.Max(largest.ProxyBodySizeBytes ?? 0, DataUploadBodyBytes),
            ProxyBufferingOff = true, // GET /api/data/objects/download-zip streams
            WebSocketServices = true, // /api/logic/notificationHub
        };
    }
}
