using System.Net;
using Billing.Core.Subjects;
using Billing.Core.Subscriptions;
using Billing.Core.Subscriptions.Lifecycle;
using Billing.Core.Usage;
using BillingDriver;
using Blocks.Genesis;
using Identifier.DomainService.Access;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// A project's billing, for the console's project billing page, over the in-process billing driver
/// (<see cref="IBillingDriverService"/>). Billing bills the Blocks root project's customers: each OS project (tenant group) is a
/// billing subject whose external id is the tenant group id (<see cref="ProjectBillingIds"/>), set up by the Worker when the
/// project is. Each action needs billing's own permission (<c>blocks-billing::&lt;area&gt;::&lt;read|write&gt;</c>); the project actions
/// are scoped to the project like the other project endpoints (<see cref="ProjectPolicyAttribute"/>): reading needs the
/// <c>settings::view</c> grant, changing the plan is the owner's. The workspace is <c>Billing:Workspace</c> (<c>test</c> unless set).
/// A driver refusal answers its status (404, 409, else 400; 503 when billing failed) with the driver's response as the body.
/// Billing is registered only when <c>Billing:TenantId</c> is set; without it every action answers 503
/// <c>billing_not_configured</c>.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
public sealed class BillingController(IConfiguration configuration, IBillingDriverService? billing = null) : ControllerBase
{
    public const string WorkspaceKey = "Billing:Workspace";
    public const string NotConfiguredCode = "billing_not_configured";
    private const int _maxListed = 100;

    private static readonly HashSet<SubscriptionStatus> _over =
        [SubscriptionStatus.Cancelled, SubscriptionStatus.Aborted, SubscriptionStatus.Ended];

    private BillingCallContext Context => new(string.IsNullOrWhiteSpace(configuration[WorkspaceKey]) ? "test" : configuration[WorkspaceKey]!.Trim());

    /// <summary>The catalog's active (published) plans.</summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::catalog::read")]
    [ActionName("Plans")]
    public async Task<IActionResult> PlansAsync(CancellationToken cancellationToken)
    {
        if (billing is null) return NotConfigured();
        var response = await billing.Catalog.Plans.ListAsync(Context, new CatalogListQuery { Status = "ACTIVE", Limit = _maxListed }, cancellationToken).ConfigureAwait(false);
        return ToResult(response);
    }

    /// <summary>The project's subject and its subscriptions (the ended ones too, newest first as billing lists them).</summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::subscriptions::read")]
    [ProjectPolicy("settings::view")]
    [ActionName("ProjectSubscription")]
    public async Task<IActionResult> ProjectSubscriptionAsync([FromQuery] string? tenantGroupId, CancellationToken cancellationToken)
    {
        if (billing is null) return NotConfigured();
        if (Missing(tenantGroupId) is { } missing) return missing;
        var context = Context;
        var subject = await billing.Subjects.GetAsync(context, ProjectBillingIds.SubjectRef(tenantGroupId!), cancellationToken).ConfigureAwait(false);
        if (!subject.IsSuccess || subject.Data is null) return ToResult(subject);

        var subscriptions = await billing.Subscriptions.ListAsync(
            context, new SubscriptionListQuery { Subject = subject.Data.Id, Limit = _maxListed }, cancellationToken).ConfigureAwait(false);
        if (!subscriptions.IsSuccess) return ToResult(subscriptions);

        return Ok(new BillingDriverResponse<ProjectBillingSubscription>
        {
            IsSuccess = true,
            StatusCode = HttpStatusCode.OK,
            Data = new ProjectBillingSubscription(subject.Data, subscriptions.Data?.Items ?? []),
        });
    }

    /// <summary>
    /// The project's usage per meter over the UTC days [<paramref name="from"/>, <paramref name="to"/>): by default from the first
    /// day of this month to tomorrow. With <paramref name="byScope"/>, per environment too.
    /// </summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::usage::read")]
    [ProjectPolicy("settings::view")]
    [ActionName("ProjectUsage")]
    public async Task<IActionResult> ProjectUsageAsync(
        [FromQuery] string? tenantGroupId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] bool byScope = false,
        CancellationToken cancellationToken = default)
    {
        if (billing is null) return NotConfigured();
        if (Missing(tenantGroupId) is { } missing) return missing;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var response = await billing.Usage.BySubjectAsync(
            Context,
            ProjectBillingIds.SubjectRef(tenantGroupId!),
            from ?? new DateOnly(today.Year, today.Month, 1),
            to ?? today.AddDays(1),
            meter: null,
            byScope ? UsageGroupBy.Scope : UsageGroupBy.None,
            cancellationToken).ConfigureAwait(false);
        return ToResult(response);
    }

    /// <summary>The project's invoices, a page at a time (<paramref name="after"/> is the previous page's <c>next</c>).</summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::invoices::read")]
    [ProjectPolicy("settings::view")]
    [ActionName("ProjectInvoices")]
    public async Task<IActionResult> ProjectInvoicesAsync(
        [FromQuery] string? tenantGroupId, [FromQuery] string? after, [FromQuery] int? limit, CancellationToken cancellationToken)
    {
        if (billing is null) return NotConfigured();
        if (Missing(tenantGroupId) is { } missing) return missing;
        var response = await billing.Invoices.ListAsync(
            Context,
            new InvoiceListQuery { Subject = ProjectBillingIds.SubjectRef(tenantGroupId!), After = after, Limit = limit is > 0 ? Math.Min(limit.Value, _maxListed) : null },
            cancellationToken).ConfigureAwait(false);
        return ToResult(response);
    }

    /// <summary>
    /// Changes the plan of the project's subscription. With <see cref="ChangeProjectPlanRequest.Preview"/> nothing is changed and
    /// the answer is the change billing would make (prices, timing), for the console to confirm first. The subscription is the
    /// project's live one, or the one named, which must be the project's. The call's idempotency key is derived from the
    /// subscription's version, the plan and the option, so a repeated click answers the same change instead of a second one.
    /// </summary>
    [HttpPost]
    [ProtectedEndPoint("blocks-billing::subscriptions::write")]
    [ProjectPolicy(OwnerOnly = true)]
    [ActionName("ChangePlan")]
    public async Task<IActionResult> ChangePlanAsync([FromBody] ChangeProjectPlanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (billing is null) return NotConfigured();
        if (Missing(request.TenantGroupId) is { } missing) return missing;
        if (string.IsNullOrWhiteSpace(request.Plan))
            return BadRequest(Refusal("plan", "The plan is required."));

        var context = Context;
        var subject = await billing.Subjects.GetAsync(context, ProjectBillingIds.SubjectRef(request.TenantGroupId), cancellationToken).ConfigureAwait(false);
        if (!subject.IsSuccess || subject.Data is null) return ToResult(subject);

        var listed = await billing.Subscriptions.ListAsync(
            context, new SubscriptionListQuery { Subject = subject.Data.Id, Limit = _maxListed }, cancellationToken).ConfigureAwait(false);
        if (!listed.IsSuccess) return ToResult(listed);

        var live = (listed.Data?.Items ?? []).Where(s => !_over.Contains(s.Status)).ToList();
        Subscription? subscription;
        if (!string.IsNullOrWhiteSpace(request.SubscriptionId))
        {
            subscription = live.FirstOrDefault(s => s.Id == request.SubscriptionId);
            if (subscription is null)
                return NotFound(Refusal("subscriptionId", "The project has no live subscription with this id."));
        }
        else if (live.Count == 1)
        {
            subscription = live[0];
        }
        else
        {
            return live.Count == 0
                ? NotFound(Refusal("subscription", "The project has no live subscription."))
                : Conflict(Refusal("subscriptionId", "The project has several live subscriptions; name the one to change."));
        }

        var change = new ChangePlanRequest { Plan = request.Plan.Trim(), Option = string.IsNullOrWhiteSpace(request.Option) ? null : request.Option.Trim() };
        if (!request.Preview)
        {
            context = context.WithKey($"os-change-plan-{subscription.Id}-v{subscription.Version}-{change.Plan}-{change.Option}");
        }

        var response = await billing.Subscriptions.ChangePlanAsync(context, subscription.Id, change, request.Preview, ifMatch: null, cancellationToken).ConfigureAwait(false);
        return ToResult(response);
    }

    private ObjectResult NotConfigured() =>
        StatusCode(StatusCodes.Status503ServiceUnavailable,
            Refusal(NotConfiguredCode, "Billing is not configured on this host (Billing:TenantId is not set)."));

    private BadRequestObjectResult? Missing(string? tenantGroupId) =>
        string.IsNullOrWhiteSpace(tenantGroupId) ? BadRequest(Refusal("tenantGroupId", "The project (tenantGroupId) is required.")) : null;

    private static BaseResponse Refusal(string field, string message) =>
        new() { IsSuccess = false, Errors = new Dictionary<string, string> { [field] = message } };

    /// <summary>200 with the driver's response, or the refusal's status with the response as the body.</summary>
    private ObjectResult ToResult(BillingDriverResponse response)
    {
        if (response.IsSuccess) return Ok(response);

        var status = (int)response.StatusCode switch
        {
            StatusCodes.Status404NotFound => StatusCodes.Status404NotFound,
            StatusCodes.Status409Conflict => StatusCodes.Status409Conflict,
            >= 500 => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
        return StatusCode(status, response);
    }
}

/// <summary>A project's billing subject and its subscriptions.</summary>
internal sealed record ProjectBillingSubscription(Subject Subject, IReadOnlyList<Subscription> Subscriptions);

/// <summary>The body of <see cref="BillingController.ChangePlanAsync"/>.</summary>
public sealed class ChangeProjectPlanRequest
{
    /// <summary>The project (tenant group).</summary>
    public string TenantGroupId { get; set; } = string.Empty;

    /// <summary>The new plan's code.</summary>
    public string Plan { get; set; } = string.Empty;

    /// <summary>The plan's option (billing period), or null for the plan's default.</summary>
    public string? Option { get; set; }

    /// <summary>The subscription to change, when the project has several live ones.</summary>
    public string? SubscriptionId { get; set; }

    /// <summary>True: answer the change billing would make, change nothing.</summary>
    public bool Preview { get; set; }
}
