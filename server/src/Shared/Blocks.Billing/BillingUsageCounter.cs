using Microsoft.AspNetCore.Mvc.Filters;

namespace Blocks.Billing;

/// <summary>
/// Counts what an operation's billing rule limits when billing cannot count it itself (rule limit source <c>CALLER_COUNT</c>):
/// <see cref="BillingGuardAttribute"/> asks the counter registered for its operation and sends the count as <c>current</c>.
/// An operation without a counter is checked without a count.
/// </summary>
public interface IBillingUsageCounter
{
    /// <summary>The operation code this counter serves (<see cref="BillingOperations"/>).</summary>
    string Operation { get; }

    /// <summary>The project's current count for the action about to run, or whether the action adds nothing to it.</summary>
    Task<BillingUsageCount> CountAsync(ActionExecutingContext context, CancellationToken cancellationToken);
}

/// <summary>What a <see cref="IBillingUsageCounter"/> found.</summary>
/// <param name="Current">The count in use now; null when it could not be counted (billing then checks without one).</param>
/// <param name="AddsNothing">The action does not add to the count (it re-saves something already counted): it is not checked.</param>
/// <param name="Adds">How much the action adds, when the request's size does not tell; null keeps the attribute's quantity.</param>
public readonly record struct BillingUsageCount(decimal? Current, bool AddsNothing = false, decimal? Adds = null)
{
    /// <summary>Not counted: the guard checks without a count.</summary>
    public static BillingUsageCount NotCounted => new(null);

    /// <summary>The action adds nothing to the count: the guard lets it through.</summary>
    public static BillingUsageCount Nothing => new(null, AddsNothing: true);
}
