namespace AliasTable;

public static class IngressSettingsSummary
{
    /// <summary>Data uploads need at least this many bytes on the os host (design §7.4; 101 MiB).</summary>
    public const long DataUploadBodyBytes = 105_906_176;

    /// <summary>Read and send timeout floor: the data zip stream, uploads, logic's SSE <c>Functions/StreamRun</c>.</summary>
    public const int LongTimeoutSeconds = 3600;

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
            present.Any(s => s.WebSocketServices),
            present.Any(s => s.ProxyRequestBufferingOff == true) ? true : null);
    }

    /// <summary>The settings with what the merged Api needs on the os host whatever the old ingresses said.</summary>
    public static IngressSettings WithRequiredFloor(IngressSettings largest)
    {
        ArgumentNullException.ThrowIfNull(largest);
        return largest with
        {
            ProxyBodySizeBytes = Math.Max(largest.ProxyBodySizeBytes ?? 0, DataUploadBodyBytes),
            ReadTimeoutSeconds = Math.Max(largest.ReadTimeoutSeconds ?? 0, LongTimeoutSeconds),
            SendTimeoutSeconds = Math.Max(largest.SendTimeoutSeconds ?? 0, LongTimeoutSeconds),
            ProxyRequestBufferingOff = true, // 101 MiB uploads and the 51 MiB logic webhook are streamed, not spooled
            ProxyBufferingOff = true, // GET /api/data/objects/download-zip streams; SSE on Functions/StreamRun
            WebSocketServices = true, // /api/logic/notificationHub
        };
    }
}
