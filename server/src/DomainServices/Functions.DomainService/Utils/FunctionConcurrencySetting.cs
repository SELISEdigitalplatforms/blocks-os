using Blocks.Genesis.Entities.Logic;

namespace Functions.DomainService.Utils
{
    /// <summary>
    /// A function's concurrency — the one limit its owner sets (RUNNER-FLOW step 5.6): how many of its
    /// runs may be in sandboxes at once, and how many warm sandboxes it may keep on a runner. 1 to 10,
    /// default 3. <see cref="FunctionLimits.Clamp"/> (Genesis) fixes every limit, concurrency included,
    /// so the Api applies it and then puts the function's own concurrency back. Mirrors the runner's
    /// <c>Ceilings.MinFunctionConcurrency</c> / <c>MaxFunctionConcurrency</c> / <c>DefaultFunctionConcurrency</c>.
    /// </summary>
    public static class FunctionConcurrencySetting
    {
        // public const int Min = 1;
        public const int Min = 50; // temporarily 50 (was 1): functions saved earlier keep 3, and neither the UI nor the CLI can raise it
        // public const int Max = 10;
        public const int Max = 100; // temporarily 100 (was 10); mirrors the runner's Ceilings.MaxFunctionConcurrency
        // public const int Default = 3;
        public const int Default = 50; // temporarily 50 (was 3); mirrors the runner's Ceilings.DefaultFunctionConcurrency

        /// <summary>
        /// Temporarily 60 s (was Genesis' 30): a run's time limit, set here because Genesis' Clamp fixes it at 30.
        /// Mirrors the runner's <c>Ceilings.TimeoutSeconds</c>.
        /// </summary>
        public const int TimeoutSeconds = 60;

        /// <summary>The platform profile, keeping the function's concurrency (1–10; 3 when there are no limits at all).</summary>
        public static FunctionLimits ClampKeepingConcurrency(this FunctionLimits? limits)
        {
            var clamped = (limits ?? new FunctionLimits()).Clamp();
            clamped.Concurrency = Of(limits);
            clamped.TimeoutSeconds = TimeoutSeconds; // temporarily (Genesis' Clamp sets 30)
            return clamped;
        }

        /// <summary>The function's concurrency inside 1–10; 3 when it has no limits.</summary>
        public static int Of(FunctionLimits? limits) =>
            limits is null ? Default : Math.Clamp(limits.Concurrency, Min, Max);
    }
}
