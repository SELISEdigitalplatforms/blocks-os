using System.Collections;
using System.Globalization;
using System.Reflection;
using Blocks.Genesis;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Billing;

/// <summary>
/// Asks billing (<see cref="IBillingGuardClient"/>) before the action runs; a denial answers 403
/// (<see cref="BillingRefusalResponse"/>) and the action, so its business logic, is not called. An action filter on the
/// action itself, so it runs after authorization and after the controller's filters (the project access check among them).
/// <para>
/// The project is the caller's environment (<c>BlocksContext.TenantId</c>, its tenant group), unless
/// <see cref="TenantGroupFrom"/> names a request field that carries the project; when that field is blank the action makes a
/// brand-new project, which is checked against the default plan it starts on. The quantity is 1, or the size of the request field
/// <see cref="QuantityFrom"/> (a list's count or a number). When an <see cref="IBillingUsageCounter"/> is registered for the
/// operation, its count goes along as <c>current</c> (with its quantity, if it gives one), and an action it says adds nothing is not checked.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class BillingGuardAttribute(string operation) : Attribute, IFilterFactory
{
    public string Operation { get; } = operation;

    /// <summary>A request field (argument or bound property) holding the project (tenant group) id.</summary>
    public string? TenantGroupFrom { get; init; }

    /// <summary>A request field holding the quantity: a list (its count) or a number.</summary>
    public string? QuantityFrom { get; init; }

    public bool IsReusable => false;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        new BillingGuardFilter(
            this,
            serviceProvider.GetService<IBillingGuardClient>(),
            serviceProvider.GetServices<IBillingUsageCounter>().FirstOrDefault(c => string.Equals(c.Operation, operation, StringComparison.Ordinal)));
}

/// <summary>The filter <see cref="BillingGuardAttribute"/> makes.</summary>
internal sealed class BillingGuardFilter(BillingGuardAttribute guard, IBillingGuardClient? client, IBillingUsageCounter? counter = null) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (client is null)
        {
            await next().ConfigureAwait(false);
            return;
        }

        var quantity = Quantity(context);
        var aborted = context.HttpContext.RequestAborted;
        decimal? current = null;
        if (counter is not null)
        {
            var count = await CountAsync(counter, context, aborted).ConfigureAwait(false);
            if (count.AddsNothing)
            {
                await next().ConfigureAwait(false);
                return;
            }

            current = count.Current;
            quantity = count.Adds ?? quantity;
        }

        GuardOutcome outcome;
        if (guard.TenantGroupFrom is { } groupField)
        {
            var groupId = Find(context, groupField) as string;
            outcome = string.IsNullOrWhiteSpace(groupId)
                ? await client.CheckNewProjectAsync(guard.Operation, quantity, aborted).ConfigureAwait(false)
                : await client.CheckAsync(groupId, guard.Operation, quantity, current, cancellationToken: aborted).ConfigureAwait(false);
        }
        else
        {
            var tenantId = BlocksContext.GetContext()?.TenantId;
            outcome = await client.CheckTenantAsync(tenantId ?? string.Empty, guard.Operation, quantity, current, aborted).ConfigureAwait(false);
        }

        if (outcome is { IsDenied: true, Decision: { } decision })
        {
            context.Result = BillingRefusalResponse.Forbidden(decision);
            return;
        }

        await next().ConfigureAwait(false);
    }

    /// <summary>The counter's count; a counter that fails counts nothing (the guard fails open, as for billing itself).</summary>
    private static async Task<BillingUsageCount> CountAsync(IBillingUsageCounter counter, ActionExecutingContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await counter.CountAsync(context, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A count the guard cannot get must not fail the operation.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return BillingUsageCount.NotCounted;
        }
    }

    private decimal Quantity(ActionExecutingContext context)
    {
        if (guard.QuantityFrom is not { } field) return 1;
        var value = Find(context, field);
        decimal quantity = value switch
        {
            ICollection collection => collection.Count,
            IConvertible number and not string => number.ToDecimal(CultureInfo.InvariantCulture),
            _ => 1,
        };
        return quantity > 0 ? quantity : 1;
    }

    /// <summary>The value of <paramref name="name"/>: an action argument of that name, or a property of a bound request.</summary>
    private static object? Find(ActionExecutingContext context, string name)
    {
        foreach (var (argumentName, argument) in context.ActionArguments)
        {
            if (argumentName.Equals(name, StringComparison.OrdinalIgnoreCase)) return argument;
            if (argument is null or string || argument.GetType().IsPrimitive) continue;
            var property = argument.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property is not null) return property.GetValue(argument);
        }

        return null;
    }
}
