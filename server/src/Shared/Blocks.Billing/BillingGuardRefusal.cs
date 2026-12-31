using Blocks.Genesis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Blocks.Billing;

/// <summary>
/// The standard answer to an operation billing refused: HTTP 403 with OS's usual envelope (<see cref="BaseResponse"/>:
/// <c>isSuccess</c> false, the message under <c>errors.billing</c>, which the console already shows) plus a <c>billing</c>
/// object with the details:
/// <code>
/// { "isSuccess": false, "errors": { "billing": "&lt;message&gt;" },
///   "billing": { "code": "billing_denied", "reason", "operation", "feature", "limit", "used", "requested", "plan", "upgradeHint" } }
/// </code>
/// The same shape as IAM's and Release's refusals.
/// </summary>
public sealed class BillingRefusalResponse : BaseResponse
{
    /// <summary>The key under <c>errors</c> that carries billing's message.</summary>
    public const string ErrorKey = "billing";

    public required BillingRefusalDetail Billing { get; init; }

    /// <summary>The refusal body for <paramref name="decision"/>.</summary>
    public static BillingRefusalResponse From(BillingGuardDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return new BillingRefusalResponse
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { [ErrorKey] = MessageOf(decision) },
            Billing = new BillingRefusalDetail
            {
                Reason = decision.Reason,
                Operation = decision.Operation,
                Feature = decision.Feature,
                Limit = decision.Limit,
                Used = decision.Used,
                Requested = decision.Requested,
                Plan = decision.Plan,
                UpgradeHint = decision.UpgradeHint,
            },
        };
    }

    /// <summary>Billing's user-facing message, or a generic one when billing gave none.</summary>
    public static string MessageOf(BillingGuardDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return string.IsNullOrWhiteSpace(decision.Message)
            ? $"Your plan does not allow this operation ({decision.Operation})."
            : decision.Message;
    }

    /// <summary>The 403 result for <paramref name="decision"/>.</summary>
    public static ObjectResult Forbidden(BillingGuardDecision decision) =>
        new(From(decision)) { StatusCode = StatusCodes.Status403Forbidden };
}

/// <summary>The <c>billing</c> object of a refusal.</summary>
public sealed class BillingRefusalDetail
{
    /// <summary>The code every billing refusal carries.</summary>
    public const string DeniedCode = "billing_denied";

    public string Code { get; init; } = DeniedCode;
    public required string Reason { get; init; }
    public required string Operation { get; init; }
    public string? Feature { get; init; }
    public decimal? Limit { get; init; }
    public decimal? Used { get; init; }
    public decimal? Requested { get; init; }
    public string? Plan { get; init; }
    public string? UpgradeHint { get; init; }
}
