namespace Identifier.DomainService.Projects
{
    /// <summary>
    /// Tells billing about a project once OS has set one of its environments up: the project (tenant group) is billed as a
    /// billing subject with one scope per environment, paid by an account the project owner holds. Billing lives in the
    /// <c>SeliseBlocks.BillingDriver.OS</c> package, which this domain service has no reference to: the Worker supplies the
    /// adapter over the in-process driver. An implementation never throws; project setup never fails because of billing.
    /// </summary>
    public interface IProjectBilling
    {
        /// <summary>
        /// Ensures the project's account, subject and the scope of each environment exist in billing (idempotent: called once
        /// per environment set up, so again for the same project when an environment is added).
        /// </summary>
        Task ProjectConfiguredAsync(ProjectBillingInfo project, CancellationToken cancellationToken = default);
    }

    /// <summary>What billing is told about a project.</summary>
    /// <param name="TenantGroupId">The project (tenant group) id: the subject's external id.</param>
    /// <param name="Name">The project name: the account's and the subject's name.</param>
    /// <param name="OwnerUserId">The project owner's user id: the account's OWNER member, or null when unknown.</param>
    /// <param name="OwnerEmail">The owner's e-mail address, or null when unknown.</param>
    /// <param name="Environments">The project's environments (live tenants), each a scope of the subject.</param>
    public sealed record ProjectBillingInfo(
        string TenantGroupId,
        string Name,
        string? OwnerUserId,
        string? OwnerEmail,
        IReadOnlyList<ProjectBillingEnvironment> Environments)
    {
        /// <summary>
        /// The plan the creator chose for the project (a billing plan code, see <see cref="ProjectBillingIds.PlanCode"/>), or null
        /// for the catalog's default plan. Only the project's first subscription uses it: once the subject exists it is ignored.
        /// A plan that must be paid first does not start here: the project is on the default plan until the billing team changes it (or its owner has paid for it).
        /// </summary>
        public string? PlanCode { get; init; }
    }

    /// <summary>One environment of a project.</summary>
    /// <param name="TenantId">The environment's tenant id (the scope is its lower-case form, see <see cref="ProjectBillingIds.Scope"/>).</param>
    /// <param name="Environment">The environment name (<c>dev</c>, <c>stg</c>, <c>prod</c>, ...).</param>
    public sealed record ProjectBillingEnvironment(string TenantId, string Environment)
    {
        /// <summary>Only <c>prod</c> is a production scope.</summary>
        public bool IsProduction => string.Equals(Environment, "prod", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The ids billing knows a project by. Billing's external ids and scope ids are codes (<c>^[a-z0-9][a-z0-9-]{0,62}$</c>):
    /// lower case, no colon, so the tenant id (an upper-case environment letter plus the group id) is lower-cased and the
    /// account's external id uses a hyphen.
    /// </summary>
    // Lower case is billing's rule for codes, not a comparison: CA1308's upper-case advice does not apply.
#pragma warning disable CA1308
    public static class ProjectBillingIds
    {
        private static readonly System.Text.RegularExpressions.Regex _code = new(
            "^[a-z0-9][a-z0-9-]{0,62}$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));

        /// <summary>
        /// A plan code as billing accepts it (<c>^[a-z0-9][a-z0-9-]{0,62}$</c>, surrounding blanks trimmed), or null when
        /// <paramref name="code"/> is blank or not a code. A null plan means the catalog's default plan.
        /// </summary>
        public static string? PlanCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            var trimmed = code.Trim();
            return _code.IsMatch(trimmed) ? trimmed : null;
        }

        /// <summary>Whether <paramref name="code"/> is blank (the default plan) or a plan code billing accepts.</summary>
        public static bool IsBlankOrPlanCode(string? code) => string.IsNullOrWhiteSpace(code) || PlanCode(code) is not null;

        /// <summary>The subject's external id: the tenant group id, lower case.</summary>
        public static string SubjectExternalId(string tenantGroupId)
        {
            ArgumentNullException.ThrowIfNull(tenantGroupId);
            return tenantGroupId.Trim().ToLowerInvariant();
        }

        /// <summary>How a driver call addresses the subject: <c>ext:&lt;external id&gt;</c>.</summary>
        public static string SubjectRef(string tenantGroupId) => "ext:" + SubjectExternalId(tenantGroupId);

        /// <summary>The account's external id: <c>project-&lt;tenant group id&gt;</c>.</summary>
        public static string AccountExternalId(string tenantGroupId) => "project-" + SubjectExternalId(tenantGroupId);

        /// <summary>The scope id of an environment: its tenant id, lower case. Usage events name this scope.</summary>
        public static string Scope(string tenantId)
        {
            ArgumentNullException.ThrowIfNull(tenantId);
            return tenantId.Trim().ToLowerInvariant();
        }
    }
#pragma warning restore CA1308

    /// <summary>The default for hosts without the billing driver (the Api, tests): billing is not told anything.</summary>
    public sealed class NoProjectBilling : IProjectBilling
    {
        public Task ProjectConfiguredAsync(ProjectBillingInfo project, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
