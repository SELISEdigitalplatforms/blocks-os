using System.Net;
using Billing.Core.Accounts;
using Billing.Core.Catalog;
using Billing.Core.Checkout;
using Billing.Core.Subjects;
using Billing.Core.Subscriptions;
using Billing.Core.Subscriptions.Lifecycle;
using Billing.Core.Usage;
using BillingDriver;
using Blocks.Billing;
using Blocks.Genesis;
using Identifier.DomainService.Access;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Mvc;
using CreateCheckoutSessionRequest = Billing.Api.Public.Contracts.CreateCheckoutSessionRequest;
using PricingPage = Billing.Api.Public.Contracts.PricingPage;
using TermsChange = BillingDriver.TermsChange;

namespace Api.Controllers.Os;

/// <summary>
/// A project's billing, for the console's project billing page, over the in-process billing driver
/// (<see cref="IBillingDriverService"/>). Billing bills the Blocks root project's customers: each OS project (tenant group) is a
/// billing subject whose external id is the tenant group id (<see cref="ProjectBillingIds"/>), set up by the Worker when the
/// project is. Each action needs billing's own permission (<c>blocks-billing::&lt;area&gt;::&lt;read|write&gt;</c>); the project actions
/// are scoped to the project like the other project endpoints (<see cref="ProjectPolicyAttribute"/>): reading needs the
/// <c>settings::view</c> grant, changing the plan is the owner's. The workspace is <c>Billing:Workspace</c> (<c>live</c> unless set).
/// A driver refusal answers its status (404, 409, else 400; 503 when billing failed) with the driver's response as the body.
/// Billing is registered only when <c>Billing:Enabled</c> is true; without it every action answers 503
/// <c>billing_not_configured</c>.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
public sealed class BillingController(IConfiguration configuration, IBillingDriverService? billing = null) : ControllerBase
{
    public const string WorkspaceKey = "Billing:Workspace";
    public const string NotConfiguredCode = "billing_not_configured";
    public const string CheckoutNotConfiguredCode = "checkout_not_configured";
    public const string CheckoutPageKey = "Billing:Payments:Pages:Checkout";
    public const string PlanNotSelfServeCode = "plan_not_self_serve";
    public const string PlanNotEligibleCode = "plan_not_eligible";
    public const string PlanChangeOfflineCode = "plan_change_offline";
    private const int _maxListed = 100;
    private const int _maxCheckoutAttempts = 3;

    private static readonly HashSet<SubscriptionStatus> _over =
        [SubscriptionStatus.Cancelled, SubscriptionStatus.Aborted, SubscriptionStatus.Ended];

    private BillingCallContext Context => new(string.IsNullOrWhiteSpace(configuration[WorkspaceKey]) ? "live" : configuration[WorkspaceKey]!.Trim());

    /// <summary>The catalog's active (published) plans.</summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::catalog::read")]
    [RootConsoleApi]
    [ActionName("Plans")]
    public async Task<IActionResult> PlansAsync(CancellationToken cancellationToken)
    {
        if (billing is null) return NotConfigured();
        var response = await billing.Catalog.Plans.ListAsync(Context, new CatalogListQuery { Status = "ACTIVE", Limit = _maxListed }, cancellationToken).ConfigureAwait(false);
        return ToResult(response);
    }

    /// <summary>
    /// What each active plan costs and includes, for the console's plan screen: billing's pricing page of every product line that has
    /// an active plan (prices per billing period, unit and usage prices, trial, features and limits). The prices are in
    /// <paramref name="currency"/> (a project's subscription currency), or in the currency of the line's default plan. A plan billing
    /// leaves off its pricing page (not offered in the currency, or not for everyone) has no preview here, though <c>Plans</c> lists it.
    /// </summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::catalog::read")]
    [RootConsoleApi]
    [ActionName("PlanPreviews")]
    public async Task<IActionResult> PlanPreviewsAsync([FromQuery] string? currency, CancellationToken cancellationToken)
    {
        if (billing is null) return NotConfigured();
        var context = Context;
        var listed = await billing.Catalog.Plans.ListAsync(context, new CatalogListQuery { Status = "ACTIVE", Limit = _maxListed }, cancellationToken).ConfigureAwait(false);
        if (!listed.IsSuccess) return ToResult(listed);

        var pages = new List<PricingPage>();
        foreach (var line in (listed.Data?.Items ?? []).Where(p => p.Plan.ActiveVersion is not null).GroupBy(p => p.Plan.ProductLine, StringComparer.Ordinal))
        {
            var lineCurrency = currency?.Trim();
            if (string.IsNullOrEmpty(lineCurrency))
            {
                var basis = line.OrderByDescending(p => p.IsDefault).ThenBy(p => p.Plan.LadderRank).First().Plan;
                var version = await billing.Catalog.Plans.GetVersionAsync(context, basis.Code, basis.ActiveVersion!.Value, cancellationToken).ConfigureAwait(false);
                if (!version.IsSuccess || version.Data is null) return ToResult(version);
                lineCurrency = version.Data.Currency;
            }

            var page = await billing.Catalog.PricingPageAsync(context, line.Key, lineCurrency, cancellationToken).ConfigureAwait(false);
            if (!page.IsSuccess || page.Data is null) return ToResult(page);
            pages.Add(page.Data);
        }

        return Ok(new BillingDriverResponse<IReadOnlyList<PricingPage>> { IsSuccess = true, StatusCode = HttpStatusCode.OK, Data = pages });
    }

    /// <summary>The project's subject and its subscriptions (the ended ones too, newest first as billing lists them).</summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::subscriptions::read")]
    [ProjectPolicy("settings::view")]
    [RootConsoleApi]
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

        // Offline: the page offers no plan change (ChangePlan refuses it). An account that cannot be read leaves that to ChangePlan.
        var offline = subject.Data.CollectionMode == CollectionMode.Offline;
        if (subject.Data.CollectionMode is null && !string.IsNullOrEmpty(subject.Data.AccountId))
        {
            var account = await billing.Accounts.GetAsync(context, subject.Data.AccountId, cancellationToken).ConfigureAwait(false);
            offline = account.IsSuccess && account.Data is not null && IsOffline(subject.Data, account.Data);
        }

        return Ok(new BillingDriverResponse<ProjectBillingSubscription>
        {
            IsSuccess = true,
            StatusCode = HttpStatusCode.OK,
            Data = new ProjectBillingSubscription(subject.Data, subscriptions.Data?.Items ?? [], offline),
        });
    }

    /// <summary>
    /// The project's usage per meter over the UTC days [<paramref name="from"/>, <paramref name="to"/>): by default from the first
    /// day of this month to tomorrow. With <paramref name="byScope"/>, per environment too.
    /// </summary>
    [HttpGet]
    [ProtectedEndPoint("blocks-billing::usage::read")]
    [ProjectPolicy("settings::view")]
    [RootConsoleApi]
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
    [RootConsoleApi]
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
        // The share key opens the invoice's public pay page to anyone who has it: it is billing's to send, not for the console.
        foreach (var invoice in response.Data?.Items ?? []) invoice.ShareKey = null;
        return ToResult(response);
    }

    /// <summary>
    /// Changes the plan of the project's subscription. With <see cref="ChangeProjectPlanRequest.Preview"/> nothing is changed and
    /// the answer is the change billing would make (prices, timing), for the console to confirm first. The subscription is the
    /// project's live one, or the one named, which must be the project's. The call's idempotency key is derived from the
    /// subscription's version, the plan and the option, so a repeated click answers the same change instead of a second one.
    /// Checkout first: when the account has no usable payment method (<see cref="LacksUsableMethod"/>) and the change bills something
    /// now, nothing is changed and the answer is a <see cref="ProjectPlanCheckout"/> (the console sends the customer to its URL);
    /// 503 <c>checkout_not_configured</c> when billing has no checkout page. A change that bills nothing now, and any change of an
    /// account with a payment method, is made at once as before.
    /// </summary>
    [HttpPost]
    [ProtectedEndPoint("blocks-billing::subscriptions::write")]
    [ProjectPolicy(OwnerOnly = true)]
    [RootConsoleApi]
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

        // An offline customer is invoiced and pays later: a change it made itself would run unpaid until the invoice's dunning
        // catches up, so its plan is changed by the operator, in billing, once agreed.
        var account = await billing.Accounts.GetAsync(
            context, string.IsNullOrEmpty(subscription.AccountId) ? subject.Data.AccountId : subscription.AccountId, cancellationToken).ConfigureAwait(false);
        if (!account.IsSuccess || account.Data is null) return ToResult(account);
        if (IsOffline(subject.Data, account.Data))
            return StatusCode(StatusCodes.Status403Forbidden,
                Refusal(PlanChangeOfflineCode, "This project pays by invoice, so its plan is changed by our team. Contact us to change it."));

        // A custom plan (contact sales) is sold by hand, as billing's own portal holds (plan_not_self_serve): the owner cannot pick it here.
        var target = await billing.Catalog.Plans.GetAsync(context, change.Plan, cancellationToken).ConfigureAwait(false);
        if (!target.IsSuccess || target.Data is null) return ToResult(target);
        if (target.Data.Plan.Type == PlanType.Custom)
            return StatusCode(StatusCodes.Status403Forbidden,
                Refusal(PlanNotSelfServeCode, "This plan is arranged with sales, not changed here. Contact sales to move to it."));

        // Nor a plan kept for certain countries or accounts, unless the project is on it already (an option change).
        var eligibility = target.Data.Plan.Eligibility;
        if (change.Plan != subscription.Plan
            && !BillingPlanEligibility.Allows(eligibility.Countries, eligibility.AccountProperties, account.Data.BillingAddress?.Country, account.Data.CustomProperties))
            return StatusCode(StatusCodes.Status403Forbidden,
                Refusal(PlanNotEligibleCode, "This plan is not offered to this project's billing account."));

        if (request.Preview)
        {
            var previewed = await billing.Subscriptions.ChangePlanAsync(context, subscription.Id, change, preview: true, ifMatch: null, cancellationToken).ConfigureAwait(false);
            return ToResult(previewed);
        }

        // Checkout first: an online account without a usable payment method pays for a change that bills now at billing's checkout,
        // and the plan changes only once that payment succeeds. Charging it here would fail and leave the subscription past due.
        if (LacksUsableMethod(subject.Data, account.Data))
        {
            var priced = await billing.Subscriptions.ChangePlanAsync(context, subscription.Id, change, preview: true, ifMatch: null, cancellationToken).ConfigureAwait(false);
            if (!priced.IsSuccess) return ToResult(priced);
            if (DueNow(priced.Data) > 0)
                return await CheckoutAsync(context, request.TenantGroupId, subject.Data, subscription, change, cancellationToken).ConfigureAwait(false);
        }

        var keyed = context.WithKey($"os-change-plan-{subscription.Id}-v{subscription.Version}-{change.Plan}-{change.Option}");
        var response = await billing.Subscriptions.ChangePlanAsync(keyed, subscription.Id, change, preview: false, ifMatch: null, cancellationToken).ConfigureAwait(false);
        return ToResult(response);
    }

    /// <summary>Whether the project is collected offline (invoiced, paid outside billing): the subject's mode, else its account's.</summary>
    internal static bool IsOffline(Subject subject, Account account) =>
        (subject.CollectionMode ?? account.CollectionMode) == CollectionMode.Offline;

    /// <summary>
    /// Billing's own rule for a self-serve plan change (its portal's V28): an online account needs an active default payment method;
    /// an offline subject or account is invoiced and needs none.
    /// </summary>
    internal static bool LacksUsableMethod(Subject subject, Account account) =>
        !IsOffline(subject, account)
        && (!account.PaymentMethodOnFile || string.IsNullOrEmpty(account.DefaultPaymentMethodId));

    /// <summary>
    /// What the change bills at once (minor units): the lines of every intent but the credit notes. A change scheduled for the period
    /// end bills nothing now.
    /// </summary>
    internal static long DueNow(TermsChange? change) =>
        change is null || change.ScheduledEvent is not null
            ? 0
            : change.Intents.Where(i => i.Kind != IntentKind.CreditNote).Sum(i => i.Lines.Sum(l => l.Amount));

    /// <summary>
    /// Opens billing's checkout for the change, for the console to send the customer to. The way back (success and cancel) is the
    /// project's Subscription Usage page on the origin of billing's checkout page template (<c>Billing:Payments:Pages:Checkout</c>):
    /// that page is the console's own, so its origin is the console's, from configuration and never from the request. Without the
    /// template billing cannot give a checkout link, and the change is refused rather than charged without a method.
    /// The key follows the subscription's version, plan and option, so a repeated click opens the same session; a session that is no
    /// longer open (expired or cancelled) is followed by a new one, keyed after it.
    /// </summary>
    private async Task<IActionResult> CheckoutAsync(
        BillingCallContext context, string tenantGroupId, Subject subject, Subscription subscription, ChangePlanRequest change, CancellationToken cancellationToken)
    {
        if (ConsoleOrigin() is not { } origin) return CheckoutNotConfigured();

        var back = $"{origin}/app/project/{Uri.EscapeDataString(tenantGroupId.Trim())}/subscription-usage";
        var create = new CreateCheckoutSessionRequest(
            subject.Id, change.Plan, change.Option, null, null, null, null, null, null, back, back, null,
            new Dictionary<string, string> { ["source"] = "os-change-plan", ["tenantGroupId"] = tenantGroupId.Trim(), ["subscriptionId"] = subscription.Id });
        var key = $"os-change-plan-checkout-{subscription.Id}-v{subscription.Version}-{change.Plan}-{change.Option}";

        for (var attempt = 0; ; attempt++)
        {
            var created = await billing!.CheckoutSessions.CreateAsync(context.WithKey(key), create, cancellationToken).ConfigureAwait(false);
            if (!created.IsSuccess || created.Data is null) return ToResult(created);
            var session = created.Data;
            if ((session.Status is CheckoutStatus.Expired or CheckoutStatus.Cancelled) && attempt < _maxCheckoutAttempts)
            {
                key = $"os-change-plan-checkout-{subscription.Id}-v{subscription.Version}-{change.Plan}-{change.Option}-after-{session.Id}";
                continue;
            }
            if (string.IsNullOrWhiteSpace(session.Url)) return CheckoutNotConfigured();

            return Ok(new BillingDriverResponse<ProjectPlanCheckout>
            {
                IsSuccess = true,
                StatusCode = HttpStatusCode.OK,
                Data = new ProjectPlanCheckout(session.Url, session.Id, session.AmountDueNow, session.Currency, session.ExpiresAt),
            });
        }
    }

    /// <summary>The origin (scheme, host, port) of <c>Billing:Payments:Pages:Checkout</c>, or null when it is not an absolute http(s) URL.</summary>
    private string? ConsoleOrigin()
    {
        var template = configuration[CheckoutPageKey];
        if (string.IsNullOrWhiteSpace(template)
            || !Uri.TryCreate(template.Trim().Replace("{id}", "id", StringComparison.Ordinal).Replace("{key}", "key", StringComparison.Ordinal), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return null;
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private ObjectResult CheckoutNotConfigured() =>
        StatusCode(StatusCodes.Status503ServiceUnavailable,
            Refusal(CheckoutNotConfiguredCode,
                "This plan change must be paid first, but billing's checkout page is not configured on this host (Billing:Payments:Pages:Checkout). Add a payment method, or ask the operator to configure the checkout."));

    private ObjectResult NotConfigured() =>
        StatusCode(StatusCodes.Status503ServiceUnavailable,
            Refusal(NotConfiguredCode, "Billing is not configured on this host (Billing:Enabled is not true)."));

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
/// <param name="Offline">The project pays by invoice (collected offline): its plan is changed by the operator, not here.</param>
internal sealed record ProjectBillingSubscription(Subject Subject, IReadOnlyList<Subscription> Subscriptions, bool Offline);

/// <summary>
/// The answer of <see cref="BillingController.ChangePlanAsync"/> when the change must be paid first: nothing changed yet, and the
/// customer pays at <see cref="CheckoutUrl"/> (billing's checkout; its key is in the fragment). The plan changes once the payment succeeds.
/// </summary>
public sealed record ProjectPlanCheckout(string CheckoutUrl, string SessionId, long AmountDueNow, string Currency, DateTimeOffset ExpiresAt);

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
