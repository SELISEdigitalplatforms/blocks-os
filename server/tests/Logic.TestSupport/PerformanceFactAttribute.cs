using Xunit;

namespace Logic.TestSupport
{
    /// <summary>Runs only when BLOCKS_PERF_TESTS=1, so CI and coverage runs never assert timings on shared runners.</summary>
    public sealed class PerformanceFactAttribute : FactAttribute
    {
        public const string EnvironmentVariable = "BLOCKS_PERF_TESTS";

        public PerformanceFactAttribute()
        {
            if (Environment.GetEnvironmentVariable(EnvironmentVariable) != "1")
                Skip = $"Performance harness; set {EnvironmentVariable}=1 and run in Release.";
        }
    }
}
