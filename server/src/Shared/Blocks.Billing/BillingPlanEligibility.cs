namespace Blocks.Billing;

/// <summary>
/// Billing's rule for who a plan is offered to (its <c>Eligibility.Allows</c>, which checkout and the customer portal hold). The driver's
/// plan change does not check it, since an operator may move a customer to any plan, so OS checks it wherever the customer picks the plan.
/// Plain values rather than the driver's types: this project has no reference to the driver.
/// </summary>
public static class BillingPlanEligibility
{
    /// <summary>
    /// Whether the account may have the plan: its billing country must be listed when countries are, and each listed account property must
    /// have one of its values. Nothing listed allows every account.
    /// </summary>
    public static bool Allows(
        IReadOnlyCollection<string>? countries, IReadOnlyDictionary<string, List<string>>? properties,
        string? accountCountry, IReadOnlyDictionary<string, string>? accountProperties)
    {
        if (countries is { Count: > 0 } && !countries.Contains(accountCountry ?? "", StringComparer.OrdinalIgnoreCase)) return false;
        foreach (var (key, values) in properties ?? new Dictionary<string, List<string>>())
        {
            if (values is not { Count: > 0 }) continue;
            if (accountProperties is null || !accountProperties.TryGetValue(key, out var have) || !values.Contains(have, StringComparer.Ordinal)) return false;
        }

        return true;
    }
}
