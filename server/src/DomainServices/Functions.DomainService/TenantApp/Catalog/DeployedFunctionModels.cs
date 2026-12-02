namespace Functions.DomainService.TenantApp.Catalog
{
    /// <summary>One declared route of a function (<c>{ method, path }</c> of its settings).</summary>
    public sealed record FunctionRouteView(string Method, string Path);

    /// <summary>The access rules of a private function (roles and permissions a caller's token must carry).</summary>
    public sealed record FunctionAccessView(
        IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions, string RoleMatch, string PermissionMatch, string Combine);

    /// <summary>
    /// A function of the live (deployed) commit, as the workflow editor needs it. <see cref="NeedsSignedInCaller"/> is
    /// true for a private function (the call is refused without a token); <see cref="HasAccessRules"/> when it also
    /// asks for roles or permissions.
    /// </summary>
    public sealed record DeployedFunctionView(
        string Id, string Name, string Visibility, IReadOnlyList<string> Triggers, IReadOnlyList<FunctionRouteView> Routes,
        FunctionAccessView? Access)
    {
        public bool NeedsSignedInCaller => Visibility != DeployedFunctionReader.Public;
        public bool HasAccessRules => Access is { } access && (access.Roles.Count > 0 || access.Permissions.Count > 0);
        public bool CanBeCalledOverHttp => Triggers.Contains(DeployedFunctionReader.HttpTrigger);
    }

    /// <summary>The functions of the live commit; <see cref="CommitId"/> is null when nothing is deployed.</summary>
    public sealed record DeployedFunctionsView(string? CommitId, IReadOnlyList<DeployedFunctionView> Functions);
}
