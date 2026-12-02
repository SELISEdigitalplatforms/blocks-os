namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>Limits of the monitor intake (os-monitor.yaml, MONITOR_LIMITS in the contracts).</summary>
    public static class MonitorLimits
    {
        public const int MaxBatchItems = 500;
        public const int MaxServiceBatchItems = 2000;
        public const int MaxLogMessageChars = 2048;
        /// <summary>The pod caps data at 4 KB; a little room for JSON escaping.</summary>
        public const int MaxLogDataChars = 8192;
        public const int MaxIdChars = 128;
        public const int MaxPodNameChars = 253;
        public const int MaxEventMessageChars = 1000;
        public const long MaxRunDurationMs = 15 * 60_000;
        public const long MaxRunBytes = 1024L * 1024 * 1024;

        /// <summary>A sender time further off than this from the OS clock is refused (item dropped).</summary>
        public static readonly TimeSpan MaxClockSkew = TimeSpan.FromDays(1);

        /// <summary>Latency bucket upper bounds in ms (LATENCY_BOUNDS_MS); the last bucket has no upper bound.</summary>
        public static readonly IReadOnlyList<long> LatencyBoundsMs = [5, 10, 25, 50, 100, 250, 500, 1_000, 2_500, 5_000, 10_000, 30_000];

        public static int HistogramBuckets => LatencyBoundsMs.Count + 1;

        /// <summary>The p-th percentile (0..1) of a histogram: the upper bound of the bucket that holds it; 0 when empty.</summary>
        public static long PercentileMs(IReadOnlyList<long> histogram, double p)
        {
            ArgumentNullException.ThrowIfNull(histogram);
            var total = histogram.Sum();
            if (total == 0) return 0;
            var wanted = (long)Math.Ceiling(total * p);
            long seen = 0;
            for (var index = 0; index < histogram.Count; index++)
            {
                seen += histogram[index];
                if (seen >= wanted) return index < LatencyBoundsMs.Count ? LatencyBoundsMs[index] : LatencyBoundsMs[^1] * 2;
            }
            return LatencyBoundsMs[^1] * 2;
        }
    }
}
