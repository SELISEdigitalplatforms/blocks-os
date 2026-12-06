using Blocks.Genesis;

namespace Functions.DomainService.TenantApp.RunGrants
{
    /// <summary>
    /// What to hold: the Genesis grant is written for <paramref name="Caller"/> (with the version material IAM checks on
    /// every exchange), bound to one run of one function, serving attempts <paramref name="FirstAttempt"/> to
    /// <paramref name="MaxAttempts"/>.
    /// </summary>
    public sealed record RunGrantHoldPlan(BlocksContext Caller, string TokenVersion, string SecurityStamp, string RunId, string FunctionId, int MaxAttempts, int FirstAttempt);

    /// <summary>The hold steps both kinds of run grants share (HTTP runs and Action runs).</summary>
    internal static class RunGrantHolds
    {
        /// <summary>The fixed life of a grant (at most 2 hours).</summary>
        public static TimeSpan LifeOf(FunctionAppOptions.RunGrantOptions options)
            => TimeSpan.FromMinutes(Math.Clamp(options.Minutes, 1, FunctionAppOptions.RunGrantOptions.MaxMinutes));

        public static RunGrantCaps CapsOf(FunctionAppOptions.RunGrantOptions options)
            => new(Math.Max(1, options.MaxPerTenant), Math.Max(1, options.MaxPerUser));

        /// <summary>
        /// Writes the Genesis grant, then the run's record in one Redis script (caps, one grant per run). When the record
        /// is refused or cannot be written, the Genesis grant is deleted again, so no grant lives without its record.
        /// </summary>
        public static async Task<(RunGrantHoldOutcome Outcome, DateTimeOffset ExpiresAt)> HoldAsync(
            RunGrantParts parts, RunGrantHoldPlan plan, FunctionAppOptions.RunGrantOptions options, DateTimeOffset now)
        {
            var life = LifeOf(options);
            var grantId = await parts.Grants.CreateAsync(plan.Caller, plan.TokenVersion, plan.SecurityStamp, life);
            var record = new RunGrantRecord(plan.Caller.TenantId, plan.RunId, plan.FunctionId, plan.Caller.UserId, grantId, plan.MaxAttempts, now + life, plan.FirstAttempt);
            RunGrantHoldOutcome outcome;
            try
            {
                outcome = await parts.Store.HoldAsync(record, CapsOf(options), now);
            }
            catch
            {
                await parts.Grants.DeleteAsync(grantId);
                throw;
            }

            if (outcome != RunGrantHoldOutcome.Held) await parts.Grants.DeleteAsync(grantId);
            return (outcome, record.ExpiresAt);
        }
    }
}
