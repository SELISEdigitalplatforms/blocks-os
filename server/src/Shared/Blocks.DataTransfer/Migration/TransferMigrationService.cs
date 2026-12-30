using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Blocks.DataTransfer.Migration;

/// <summary>The order steps run in, so what an item points to exists first; areas not listed run last, in the order given.</summary>
public static class TransferMigrationOrder
{
    public static readonly IReadOnlyList<string> Areas =
    [
        "localization", "localization-keys", "glossary",
        "iam", "api-endpoint-settings",
        "schemas", "platform-data-access",
        "actions", "webhooks", "storage-config",
        "mail-template", "captcha", "mfa", "authentication",
        "notification-config", "push-settings",
        "proxies", "functions", TransferAreas.Workflow, TransferAreas.Scheduler,
    ];

    public static int Of(string area)
    {
        for (var i = 0; i < Areas.Count; i++)
        {
            if (string.Equals(Areas[i], area, StringComparison.Ordinal)) return i;
        }

        return Areas.Count;
    }
}

/// <summary>Finds the migration step of an area: its own registered step, else the import/export area's.</summary>
public sealed class TransferMigrationSteps(IEnumerable<ITransferMigrationStep> custom, TransferAreaRegistry areas, ITransferMigrationPlaces places)
{
    public ITransferMigrationStep? Find(string area)
    {
        if (custom.FirstOrDefault(s => string.Equals(s.Area, area, StringComparison.Ordinal)) is { } step) return step;
        return areas.Find(area) is { Kind: not TransferAreaKind.ExportOnly } definition ? new AreaMigrationStep(definition, places) : null;
    }
}

/// <summary>Environment migration over import/export (Api): review the counts, start the steps, list migrations.</summary>
public interface ITransferMigrationService
{
    /// <summary>Counts per chosen area in the target; nothing is written.</summary>
    Task<IReadOnlyList<TransferMigrationReview>> ReviewAsync(string sourceTenantId, string targetTenantId, IReadOnlyList<TransferMigrationChoice> choices, CancellationToken ct);

    /// <summary>Records the migration and queues its first step; answers the migration id.</summary>
    Task<string> StartAsync(string tenantGroupId, string sourceTenantId, string targetTenantId, IReadOnlyList<TransferMigrationChoice> choices, CancellationToken ct);

    /// <summary>The newest migrations of a project group.</summary>
    Task<IReadOnlyList<TransferMigrationRecord>> ListAsync(string tenantGroupId, CancellationToken ct);
}

public sealed partial class TransferMigrationService(
    TransferMigrationSteps steps,
    ITransferMigrationStore store,
    ITransferMigrationPlaces places,
    TimeProvider time,
    ILogger<TransferMigrationService> logger) : ITransferMigrationService
{
    private const int ListLimit = 50;

    [SuppressMessage("Design", "CA1031", Justification = "One area that can't be reviewed is reported on its row; the others go on.")]
    public async Task<IReadOnlyList<TransferMigrationReview>> ReviewAsync(
        string sourceTenantId, string targetTenantId, IReadOnlyList<TransferMigrationChoice> choices, CancellationToken ct)
    {
        var reviews = new List<TransferMigrationReview>();
        foreach (var choice in Ordered(choices))
        {
            if (steps.Find(choice.Area) is not { } step)
            {
                reviews.Add(new TransferMigrationReview { Area = choice.Area, ReasonCode = DataTransferCodes.HandlerMissing });
                continue;
            }

            try
            {
                var run = new TransferMigrationRun(sourceTenantId, targetTenantId, choice.UpdateExisting, choice.CopySecrets, string.Empty);
                reviews.Add(await step.ReviewAsync(run, ct).ConfigureAwait(false));
            }
            catch (DataTransferException ex)
            {
                reviews.Add(new TransferMigrationReview { Area = choice.Area, ReasonCode = ex.Code });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogReviewFailed(logger, choice.Area, ex.GetType().Name);
                reviews.Add(new TransferMigrationReview { Area = choice.Area, ReasonCode = DataTransferCodes.InternalError });
            }
        }

        return reviews;
    }

    public async Task<string> StartAsync(
        string tenantGroupId, string sourceTenantId, string targetTenantId, IReadOnlyList<TransferMigrationChoice> choices, CancellationToken ct)
    {
        var context = BlocksContext.GetContext() ?? throw new InvalidOperationException("A migration needs a signed-in user.");
        var plans = new List<TransferMigrationStepPlan>();
        foreach (var choice in Ordered(choices))
        {
            var step = steps.Find(choice.Area) ?? throw new DataTransferException(DataTransferCodes.HandlerMissing, 404,
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["area"] = choice.Area });
            plans.Add(new TransferMigrationStepPlan { Area = step.Area, Queue = step.Queue, UpdateExisting = choice.UpdateExisting, CopySecrets = choice.CopySecrets });
        }

        if (plans.Count == 0) throw new DataTransferException(DataTransferCodes.NoItems, 400);

        var record = new TransferMigrationRecord
        {
            Id = Guid.NewGuid().ToString(),
            TenantGroupId = tenantGroupId,
            ProjectKey = sourceTenantId,
            TargetedProjectKey = targetTenantId,
            CreatedBy = context.UserId,
            CreatedDate = time.GetUtcNow().UtcDateTime,
            Status = TransferMigrationStatuses.Running,
            Steps = [.. plans.Select(p => new TransferMigrationStepRecord { Area = p.Area })],
        };
        await store.InsertAsync(context.TenantId, record, ct).ConfigureAwait(false);

        var plan = new TransferMigrationPlan
        {
            MigrationId = record.Id,
            RecordTenantId = context.TenantId,
            SourceTenantId = sourceTenantId,
            TargetTenantId = targetTenantId,
            Steps = plans,
            Index = 0,
        };

        // The step jobs live in the target and run as this user there.
        await places.InAsync(targetTenantId, sp => sp.GetRequiredService<IDataTransferJobService>().StartMigrationStepAsync(plan, ct)).ConfigureAwait(false);
        return record.Id;
    }

    public Task<IReadOnlyList<TransferMigrationRecord>> ListAsync(string tenantGroupId, CancellationToken ct)
    {
        var tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
        return store.ListAsync(tenantId, tenantGroupId, ListLimit, ct);
    }

    private static IEnumerable<TransferMigrationChoice> Ordered(IReadOnlyList<TransferMigrationChoice> choices) =>
        (choices ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c?.Area))
            .GroupBy(c => c.Area, StringComparer.Ordinal)
            .Select(g => g.First())
            .Select((c, i) => (c, i))
            .OrderBy(x => TransferMigrationOrder.Of(x.c.Area))
            .ThenBy(x => x.i)
            .Select(x => x.c);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Migration review of area {Area} failed ({ExceptionType}).")]
    private static partial void LogReviewFailed(ILogger logger, string area, string exceptionType);
}

/// <summary>
/// Runs one step job (Worker): applies the step, saves its result on the migration record, then queues the next step,
/// so steps run one after another even across worker parts. A step that fails is recorded and the next one still runs.
/// </summary>
public sealed partial class TransferMigrationJobRunner(
    TransferMigrationSteps steps,
    ITransferMigrationStore store,
    IDataTransferJobService jobs,
    IMemberAccess memberAccess,
    TimeProvider time,
    ILogger<TransferMigrationJobRunner> logger)
{
    private const int MaxProblems = 200;

    [SuppressMessage("Design", "CA1031", Justification = "A failed step is recorded on the migration and the next step still runs.")]
    public async Task RunAsync(DataTransferJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var plan = JsonSerializer.Deserialize<TransferMigrationPlan>(job.ParametersJson ?? "{}", DataTransferJson.Options);
        if (plan is null || plan.Index < 0 || plan.Index >= plan.Steps.Count)
        {
            Fail(job, DataTransferCodes.InvalidChoices);
            return;
        }

        var stepPlan = plan.Steps[plan.Index];
        var record = new TransferMigrationStepRecord { Area = stepPlan.Area, JobId = job.JobId, Status = TransferMigrationStatuses.Running };
        try
        {
            var step = steps.Find(stepPlan.Area) ?? throw new DataTransferException(DataTransferCodes.HandlerMissing, 404);
            // Asked again for every step: the access may have been taken away while the migration waited or ran.
            var userId = BlocksContext.GetContext()?.UserId ?? string.Empty;
            if (!await TransferMigrationAccess.HasFullAccessAsync(memberAccess, userId, plan.SourceTenantId, plan.TargetTenantId, ct).ConfigureAwait(false))
            {
                throw new DataTransferException(DataTransferCodes.MigrationNeedsFullAccess, 403);
            }

            var run = new TransferMigrationRun(plan.SourceTenantId, plan.TargetTenantId, stepPlan.UpdateExisting, stepPlan.CopySecrets, job.JobId);
            var result = await step.ApplyAsync(run, ct).ConfigureAwait(false);
            job.Status = TransferStatuses.Done;
            job.ReasonCode = null;
            job.ImportResultJson = JsonSerializer.Serialize(result, DataTransferJson.Options);
            job.FinishedAt = Now();
            record.Status = TransferMigrationStatuses.Done;
            record.Created = result.Created;
            record.Updated = result.Updated;
            record.Skipped = result.Skipped;
            record.Failed = result.Failed;
            record.Problems = [.. Problems(result).Take(MaxProblems)];
        }
        catch (DataTransferException ex)
        {
            Fail(job, ex.Code);
            record.Status = TransferMigrationStatuses.Failed;
            record.ReasonCode = ex.Code;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogStepFailed(logger, job.JobId, stepPlan.Area, ex.GetType().Name);
            Fail(job, DataTransferCodes.InternalError);
            record.Status = TransferMigrationStatuses.Failed;
            record.ReasonCode = DataTransferCodes.InternalError;
        }

        record.FinishedAt = Now();
        await NextAsync(plan, record, ct).ConfigureAwait(false);
    }

    [SuppressMessage("Design", "CA1031", Justification = "The record and the next step are best effort: a failure is logged, the job's own row is saved anyway.")]
    private async Task NextAsync(TransferMigrationPlan plan, TransferMigrationStepRecord record, CancellationToken ct)
    {
        var last = plan.Index == plan.Steps.Count - 1;
        try
        {
            var status = TransferMigrationStatuses.Running;
            if (last)
            {
                var saved = await store.GetAsync(plan.RecordTenantId, plan.MigrationId, ct).ConfigureAwait(false);
                var failed = record.Status == TransferMigrationStatuses.Failed
                    || (saved?.Steps.Take(plan.Index).Any(s => s.Status == TransferMigrationStatuses.Failed) ?? false);
                status = failed ? TransferMigrationStatuses.Failed : TransferMigrationStatuses.Done;
            }

            await store.SaveStepAsync(plan.RecordTenantId, plan.MigrationId, plan.Index, record, status, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRecordFailed(logger, plan.MigrationId, ex.GetType().Name);
        }

        if (last) return;
        try
        {
            await jobs.StartMigrationStepAsync(new TransferMigrationPlan
            {
                MigrationId = plan.MigrationId,
                RecordTenantId = plan.RecordTenantId,
                SourceTenantId = plan.SourceTenantId,
                TargetTenantId = plan.TargetTenantId,
                Steps = plan.Steps,
                Index = plan.Index + 1,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogNextFailed(logger, plan.MigrationId, plan.Steps[plan.Index + 1].Area, ex.GetType().Name);
            await store.SaveStepAsync(plan.RecordTenantId, plan.MigrationId, plan.Index + 1,
                new TransferMigrationStepRecord
                {
                    Area = plan.Steps[plan.Index + 1].Area,
                    Status = TransferMigrationStatuses.Failed,
                    ReasonCode = DataTransferCodes.QueueFailed,
                    FinishedAt = Now(),
                },
                TransferMigrationStatuses.Failed, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static IEnumerable<TransferMigrationProblem> Problems(ImportResult result) =>
        result.Rows
            .Where(r => r.Outcome == ImportResultRow.OutcomeFailed
                || (r.Outcome == ImportResultRow.OutcomeSkipped && r.ReasonCode is not null && r.ReasonCode != DataTransferCodes.SkippedByUser))
            .Select(r => new TransferMigrationProblem
            {
                Name = r.Name,
                Outcome = r.Outcome,
                ReasonCode = r.ReasonCode,
                Values = r.Values?.ToDictionary(v => v.Key, v => v.Value?.ToString(), StringComparer.Ordinal),
            });

    private void Fail(DataTransferJob job, string code)
    {
        job.Status = TransferStatuses.Failed;
        job.ReasonCode = code;
        job.FinishedAt = Now();
    }

    private DateTime Now() => time.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Error, Message = "Migration step job {JobId} ({Area}) failed ({ExceptionType}).")]
    private static partial void LogStepFailed(ILogger logger, string jobId, string area, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Migration {MigrationId}: the step result was not saved ({ExceptionType}).")]
    private static partial void LogRecordFailed(ILogger logger, string migrationId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Migration {MigrationId}: the next step {Area} was not queued ({ExceptionType}).")]
    private static partial void LogNextFailed(ILogger logger, string migrationId, string area, string exceptionType);
}
