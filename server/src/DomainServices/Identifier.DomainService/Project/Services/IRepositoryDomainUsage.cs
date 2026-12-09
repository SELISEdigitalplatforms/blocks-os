namespace Identifier.DomainService.Projects
{
    /// <summary>
    /// Tells whether a repository of a project still serves a custom domain, so that deleting the domain, or moving
    /// it to another host, is refused while an app depends on it. The repositories live in Release, which this
    /// domain service has no reference to: the Api supplies the adapter that asks the in-process Release driver.
    /// </summary>
    public interface IRepositoryDomainUsage
    {
        /// <summary>Looks up which repository of <paramref name="projectId"/> uses <paramref name="domain"/>.</summary>
        /// <param name="projectId">The project (tenant) id. Only this project's repositories are read.</param>
        /// <param name="domain">The domain as stored in the project's applications, e.g. <c>https://app.example.com</c>.</param>
        Task<RepositoryDomainUsageResult> GetUsageAsync(string projectId, string domain);
    }

    /// <summary>The answer of <see cref="IRepositoryDomainUsage.GetUsageAsync"/>.</summary>
    /// <param name="Checked">False when the lookup could not be made; the caller then refuses (fails closed).</param>
    /// <param name="InUse">True when a non-archived repository of the project serves the domain.</param>
    /// <param name="RepoName">The repository that serves it, when <paramref name="InUse"/>.</param>
    public sealed record RepositoryDomainUsageResult(bool Checked, bool InUse, string? RepoName);

    /// <summary>
    /// The default for hosts without the Release driver (the Worker). It never calls <c>UpdateProjectAsync</c>, so
    /// it only has to build; the Api registers its own adapter before this default.
    /// </summary>
    public sealed class NoRepositoryDomainUsage : IRepositoryDomainUsage
    {
        private static readonly Task<RepositoryDomainUsageResult> NotInUse =
            Task.FromResult(new RepositoryDomainUsageResult(Checked: true, InUse: false, RepoName: null));

        public Task<RepositoryDomainUsageResult> GetUsageAsync(string projectId, string domain) => NotInUse;
    }
}
