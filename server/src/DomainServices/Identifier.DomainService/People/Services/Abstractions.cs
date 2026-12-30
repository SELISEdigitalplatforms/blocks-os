using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Blocks.Genesis.Entities.Iam;
using Identifier.DomainService.Access.History;

namespace Identifier.DomainService.People
{
    public interface IPeopleService
    {
        Task<InviteResponse> InvitePeoplesAsync(InviteRequest requests);
        Task<BaseResponse> RemoveAccessFromProjectAsync(RemoveAccessRequest request);
        Task<GetPeoplesResponse> GetPeoplesAsync(GetPeoplesRequest request);
        Task<bool> SendProjectInvitationToNewUser(CreateUserByEmailPostEvent @event);
        Task<ConfirmInvitationResponse> ConfirmInvitationAsync(ConfirmInvitationRequest request);
        Task<BaseResponse> ResendInvitationAsync(ResendInvitationRequest request);
        Task<BaseResponse> TransferOwnershipAsync(TransferOwnershipRequest request);
    }

    public interface IPeopleRepository
    {
        Task<bool> InsertPeoplesAsync(List<ProjectPeople> projectPeoples);
        Task<bool> RemovePeoplesAsync(string email, List<string> tenantIds);
        Task<(List<GetProjectPeople> peoples, long totalCount, long peoplesTotalCount, bool isOwner)> GetPeoplesAsync(GetPeoplesRequest request);
        Task<List<ProjectPeople>> GetProjectPeoplesAsync(string userId, List<string> tenantIds);
        /// <summary>Every row of these environments: the project's team, its owner and open invitations included.</summary>
        Task<List<ProjectPeople>> GetTeamAsync(List<string> tenantIds);
        Task<ProjectPeople> GetProjectPeopleAsync(string id);
        Task<List<User>> GetUsersByEmailAsync(List<string> emails);
        Task<Tenant> GetProjectByIdAsync(string tenantId);
        Task<User> GetUserByIdAsync(string userId);
        Task<bool> UpdateProjectPeoples(List<string> ids);
        Task<bool> IsOwner(string userId, List<string> tenantIds);
        /// <summary>
        /// Replaces <c>AccessPolicies</c> on every one of a member's rows in a group. Called
        /// only from <c>SaveAccessPolicy</c>: grants are group-wide, so a single-row write would
        /// leave that member's rows disagreeing with each other.
        /// </summary>
        Task<bool> UpdateAccessPoliciesAsync(List<string> itemIds, List<string> accessPolicies);
        Task<bool> UpdateProjectPeopleOwnerShipAsync(List<string> ids, bool ownerShipStatus);
        Task<ProjectPeople> GetProjectPeopleByTenantIdAndUserIdAsync(string tenantId, string userId);
        Task<User> GetUserByEmailAsync(string email);

        /// <summary>
        /// Writes a person's project page grants and environment grants in one bulk write, one update per row, with
        /// <c>LastUpdatedDate</c> and <c>LastUpdatedBy</c>. A <c>null</c> list in an update leaves that field unchanged.
        /// </summary>
        Task<bool> SaveGrantsAsync(IReadOnlyList<ProjectPeopleGrantUpdate> updates);

        /// <summary>
        /// Takes ownership from the given rows and leaves them with full access as a contributor
        /// (<c>IsCreator = false</c>, <c>FeatureGrants = ["*"]</c>).
        /// </summary>
        Task<bool> DemoteOwnerRowsAsync(List<string> ids);

        /// <summary>The user id on an owner row (<c>IsCreator</c>) of the given environments, or <c>null</c>.</summary>
        Task<string?> GetOwnerUserIdAsync(List<string> tenantIds);

        /// <summary>
        /// A console user read from the root tenant's database, whatever tenant the caller's token is for. The other
        /// user look-ups follow the token's tenant, which is a project's database inside an environment session.
        /// </summary>
        Task<User?> GetRootUserByIdAsync(string userId);

        /// <summary>Console users by id, read from the root tenant's database in one query (see <see cref="GetRootUserByIdAsync"/>).</summary>
        Task<List<User>> GetRootUsersByIdsAsync(IReadOnlyCollection<string> userIds);

        /// <summary>Project people rows by item id, in one query.</summary>
        Task<List<ProjectPeople>> GetProjectPeoplesByIdsAsync(IReadOnlyCollection<string> ids);

        /// <summary>
        /// Writes access history entries (collection <c>ProjectAccessAudits</c>, root database) in one insert. The
        /// collection's two indexes are created on first use, once per process.
        /// </summary>
        Task InsertAccessAuditsAsync(IReadOnlyCollection<ProjectAccessAudit> entries);

        /// <summary>One page of a project's access history, newest first, and the number of entries that match.</summary>
        Task<(List<ProjectAccessAudit> entries, long totalCount)> GetAccessAuditsAsync(ProjectAccessAuditQuery query, CancellationToken cancellationToken = default);

        /// <summary>Which of the given people hold a row in one of the given environments now.</summary>
        Task<List<string>> GetMemberUserIdsAsync(List<string> tenantIds, IReadOnlyCollection<string> userIds, CancellationToken cancellationToken = default);
    }

    /// <summary>One row's new grants for <see cref="IPeopleRepository.SaveGrantsAsync"/>; <c>null</c> keeps a field.</summary>
    public sealed record ProjectPeopleGrantUpdate(string ItemId, List<string>? AccessPolicies, List<string>? FeatureGrants);
}