using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Utilities;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Blocks.Genesis.Entities.Iam;
using Blocks.Notifications;
using Blocks.DataAccess.Notifications;
using Identifier.DomainService.Access.History;

namespace Identifier.DomainService.People
{
    public class PeopleService : IPeopleService
    {
        private static class ErrorCodes
        {
            public const string EmptyGroupId = "empty_group_id";
            public const string InvalidGroupId = "invalid_group_id";
            public const string InvalidEnvironment = "invalid_environment";
            public const string UserNotFound = "user_not_found";
            public const string CodeExpired = "code_expire";
            public const string AlreadySignedUp = "already_signup";
            public const string InvitationNotFound = "invitation_not_found";
        }

        private readonly ILogger<PeopleService> _logger;
        private readonly IPeopleRepository _peopleRepository;
        private readonly IPeopleInvitationMessenger _invitationMessenger;
        private readonly ICacheClient _cacheClient;
        private readonly IProjectRepository _projectRepository;
        private readonly ITenants _tenants;
        private readonly IBuiltInNotificationSender? _notificationSender;
        private readonly ITenantDbConnectionProtector _connectionProtector;
        private readonly MemberAccessSettings? _memberAccessSettings;
        private readonly IProjectAccessHistory? _accessHistory;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "DI constructor: each parameter is an injected dependency.")]
        public PeopleService(
            ILogger<PeopleService> logger,
            IPeopleRepository peopleRepository,
            IPeopleInvitationMessenger invitationMessenger,
            ICacheClient cacheClient,
            IProjectRepository projectRepository,
            ITenants tenants,
            ITenantDbConnectionProtector connectionProtector,
            IBuiltInNotificationSender? notificationSender = null,
            MemberAccessSettings? memberAccessSettings = null,
            IProjectAccessHistory? accessHistory = null)
        {
            _accessHistory = accessHistory;
            _connectionProtector = connectionProtector;
            _memberAccessSettings = memberAccessSettings;
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _peopleRepository = peopleRepository ?? throw new ArgumentNullException(nameof(peopleRepository));
            _invitationMessenger = invitationMessenger ?? throw new ArgumentNullException(nameof(invitationMessenger));
            _cacheClient = cacheClient ?? throw new ArgumentNullException(nameof(cacheClient));
            _projectRepository = projectRepository;
            _tenants = tenants;
            _notificationSender = notificationSender;
        }

        public async Task<GetPeoplesResponse> GetPeoplesAsync(GetPeoplesRequest request)
        {
            _logger.LogInformation("GetPeoplesAsync started for GroupId: {GroupId}", LogValue.Clean(request?.ProjectGroupId));

            if (request == null || string.IsNullOrWhiteSpace(request.ProjectGroupId))
            {
                _logger.LogWarning("GetPeoplesAsync called with empty or null ProjectGroupId");
                return new GetPeoplesResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { ErrorCodes.EmptyGroupId, "Project groupId is required" }
                    }
                };
            }

            var sharedEnvironments = await _projectRepository.GetProjectPeoplesAsync(request.ProjectGroupId);
            if (sharedEnvironments == null || sharedEnvironments.Count == 0)
            {
                _logger.LogError("No projects are shared with user");
                return new GetPeoplesResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                        {
                            { "no_projects", "No projects are shared with user" }
                        }
                };
            }

            try
            {
                var result = await _peopleRepository.GetPeoplesAsync(request);

                var peoples = result.peoples
                    .GroupBy(p => p.peopleDetails)
                    .Select(g => new GetPeoples
                    {
                        peopleDetails = g.Key,
                        // Grants are group-wide but stored per environment row, so the union is
                        // the person's answer. Owners hold everything implicitly and store none.
                        Role = g.Any(p => p.IsCreator) ? "owner" : "contributor",
                        AccessPolicies = [.. g.SelectMany(p => p.AccessPolicies ?? [])
                                             .Where(policy => !string.IsNullOrWhiteSpace(policy))
                                             .Distinct(StringComparer.Ordinal)
                                             .OrderBy(policy => policy, StringComparer.Ordinal)],
                        SharedEnviroments = g.Select(p => new SharedEnviroment
                        {
                            ItemId = p.ItemId,
                            TenantId = p.TenantId,
                            IsInvitationSent = p.IsInvitationSent,
                            IsInvitationConfirmed = p.IsInvitationConfirmed,
                            IsCreator = p.IsCreator,
                            Enviroment = p.Enviroment,
                            // Only the owner sets environment grants, so only the owner is shown them.
                            FeatureGrants = result.isOwner && p.FeatureGrants is not null ? [.. p.FeatureGrants] : null
                        }).ToList()
                    })
                    .ToList();

                _logger.LogInformation("GetPeoplesAsync completed successfully. Total count: {TotalCount}", result.totalCount);

                return new GetPeoplesResponse
                {
                    IsSuccess = true,
                    Peoples = peoples,
                    IsOwner = result.isOwner,
                    TotalCount = result.totalCount,
                    PeoplesTotalCount = result.peoplesTotalCount
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while getting peoples for GroupId: {GroupId}", LogValue.Clean(request.ProjectGroupId));
                throw;
            }
        }

        public async Task<InviteResponse> InvitePeoplesAsync(InviteRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.GroupId))
            {
                _logger.LogWarning("InvitePeoplesAsync called with invalid request");
                return new InviteResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { ErrorCodes.InvalidGroupId, "GroupId is required" }
                    }
                };
            }

            _logger.LogInformation("InvitePeoplesAsync started for GroupId: {GroupId}", LogValue.Clean(request.GroupId));

            try
            {
                var tenants = await _projectRepository.GetProjectIdsByGroupId(request.GroupId);

                if (tenants == null || tenants.Count == 0)
                {
                    _logger.LogWarning("No tenants found for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                    return new InviteResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.InvalidGroupId, "The given groupId is invalid" }
                        }
                    };
                }

                // Ownership is no longer checked here: [ProjectPolicy("people::invite")] on the
                // endpoint does it, before this method is reached, and grants a contributor the
                // same ability when the owner has given it to them.

                // IAM stores every email lowercased, so an address typed with different casing would otherwise
                // miss the lookup below and have a duplicate account created for it.
                request.Invitations = NormalizeInvitations(request.Invitations);

                // Ownership was checked against the group, so access may only be granted within the group.
                var foreignTenantIds = request.Invitations.Values
                    .Where(envDetails => envDetails != null)
                    .SelectMany(envDetails => envDetails)
                    .Select(env => env.TenantId)
                    .Where(tenantId => !tenants.Contains(tenantId))
                    .Distinct()
                    .ToList();

                if (foreignTenantIds.Count > 0)
                {
                    _logger.LogWarning(
                        "InvitePeoplesAsync rejected: environments {TenantIds} do not belong to GroupId: {GroupId}",
                        LogValue.Clean(string.Join(", ", foreignTenantIds)), LogValue.Clean(request.GroupId));

                    return new InviteResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.InvalidEnvironment, "One or more environments do not belong to the given groupId" }
                        }
                    };
                }

                var callerEmail = NormalizeEmail(BlocksContext.GetContext()?.UserName);

                // Checked for the whole request before anything is written, so a mixed request never
                // half-applies. Pending invitees (never activated) are not inactive and pass.
                var inactiveEmails = await FindInactiveInviteesAsync(request.Invitations, callerEmail);
                if (inactiveEmails.Count > 0)
                {
                    _logger.LogWarning("InvitePeoplesAsync rejected: {Count} inactive user(s) in the request", inactiveEmails.Count);

                    return new InviteResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { UserAccountStatus.InactiveErrorCode, UserAccountStatus.InactiveMessage(string.Join(", ", inactiveEmails)) }
                        }
                    };
                }

                var results = new Dictionary<string, string>();
                var invited = new List<ProjectAccessAudit>();

                try
                {
                    foreach (var (email, envDetails) in request.Invitations)
                    {
                        if (email == callerEmail)
                        {
                            _logger.LogWarning("Skipping the caller's own invitation for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                            results[email] = InvitationOutcomes.SkippedSelf;
                            continue;
                        }

                        if (envDetails == null || envDetails.Count == 0)
                        {
                            _logger.LogWarning("No valid project keys found for one invitation in GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                            results[email] = InvitationOutcomes.SkippedNoEnvironments;
                            continue;
                        }

                        results[email] = await ProcessInvitationForEmail(email, envDetails, tenants, invited);
                    }
                }
                finally
                {
                    // One entry per person whose rows this request created, all in one insert (SPEC38 §6.2), also
                    // when a later person's invitation fails: the rows created before it stay.
                    await RecordAsync(invited, request.GroupId);
                }

                _logger.LogInformation("InvitePeoplesAsync completed for GroupId: {GroupId}. Outcomes: {Outcomes}",
                    LogValue.Clean(request.GroupId), string.Join(", ", results.Values.GroupBy(outcome => outcome).Select(g => $"{g.Key}={g.Count()}")));

                return new InviteResponse { IsSuccess = true, Results = results };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while inviting peoples for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                throw;
            }
        }

        private static string NormalizeEmail(string? email) => email?.Trim().ToLowerInvariant() ?? string.Empty;

        /// <summary>
        /// The addresses in this request that belong to a deactivated account. Only addresses that
        /// would really be processed are looked up (not the caller, not ones without environments).
        /// </summary>
        private async Task<List<string>> FindInactiveInviteesAsync(Dictionary<string, List<EnviromentDetails>> invitations, string callerEmail)
        {
            var emails = invitations
                .Where(entry => entry.Key != callerEmail && entry.Value is { Count: > 0 })
                .Select(entry => entry.Key)
                .ToList();

            if (emails.Count == 0) return [];

            var users = await _peopleRepository.GetUsersByEmailAsync(emails) ?? [];

            return [.. users
                .Where(UserAccountStatus.IsDeactivated)
                .Select(user => NormalizeEmail(user.Email))
                .Where(email => emails.Contains(email))
                .Distinct()
                .OrderBy(email => email, StringComparer.Ordinal)];
        }

        private BaseResponse InactiveUserResponse(string operation, string? email)
        {
            _logger.LogWarning("{Operation} rejected: the user is inactive", operation);
            return new BaseResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string>
                {
                    { UserAccountStatus.InactiveErrorCode, UserAccountStatus.InactiveMessage(email) }
                }
            };
        }

        /// <summary>
        /// Lowercases the addresses and merges any that differed only by casing, so a person cannot be
        /// invited twice in one request under two spellings of the same address.
        /// </summary>
        private static Dictionary<string, List<EnviromentDetails>> NormalizeInvitations(Dictionary<string, List<EnviromentDetails>> invitations)
        {
            var normalized = new Dictionary<string, List<EnviromentDetails>>();

            foreach (var (email, envDetails) in invitations)
            {
                var normalizedEmail = NormalizeEmail(email);

                if (string.IsNullOrWhiteSpace(normalizedEmail)) continue;

                if (!normalized.TryGetValue(normalizedEmail, out var merged))
                {
                    normalized[normalizedEmail] = envDetails ?? [];
                    continue;
                }

                foreach (var env in envDetails ?? [])
                {
                    if (!merged.Any(e => e.TenantId == env.TenantId)) merged.Add(env);
                }
            }

            return normalized;
        }

        /// <summary>
        /// An account that cannot sign in yet needs an activation key in its invitation mail, and only IAM can
        /// mint one. True for someone with no account at all, and for one that was never activated.
        /// </summary>
        private static bool NeedsActivationKey(User? user) => user == null || !user.Active || !user.IsVerified;

        private async Task<string> ProcessInvitationForEmail(string email, List<EnviromentDetails> enviromentDetails, List<string> tenants, List<ProjectAccessAudit> invited)
        {
            var existingUsers = await _peopleRepository.GetUsersByEmailAsync(new List<string> { email });
            var user = existingUsers?.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));

            // No account yet: IAM has to create it before any project people row may reference it.
            if (user == null)
            {
                _logger.LogInformation("The invited address has no account yet. Creating new user.");
                await RequestInvitationFromIam(email, enviromentDetails, forceInvitation: false);
                return InvitationOutcomes.UserCreationRequested;
            }

            var existingPeople = await _peopleRepository.GetProjectPeoplesAsync(user.ItemId, tenants) ?? new List<ProjectPeople>();
            var existingTenantIds = existingPeople.Select(p => p.TenantId).ToList();
            var newEnviroments = enviromentDetails.Where(e => !existingTenantIds.Contains(e.TenantId)).ToList();

            if (newEnviroments.Count == 0)
            {
                _logger.LogInformation("User {UserId} already has access to all requested projects", user.ItemId);
                return InvitationOutcomes.AlreadyHasAccess;
            }

            // Holding a row is not the same as having accepted it. Only someone who already accepted an
            // invitation into this group (or owns it) may be added to further environments without confirming.
            var hasAcceptedInvitation = existingPeople.Any(p => p.IsInvitationConfirmed || p.IsCreator);

            if (hasAcceptedInvitation)
            {
                var grantedRows = BuildProjectPeoples(user, newEnviroments, isInvitationConfirmed: true, existingPeople);
                await _peopleRepository.InsertPeoplesAsync(grantedRows);
                invited.Add(InvitedEntry(user, grantedRows, existingPeople.Count > 0, BlocksContext.GetContext()?.UserId));
                _logger.LogInformation("Granted {Count} environments to already-accepted user: {UserId}", newEnviroments.Count, user.ItemId);
                return InvitationOutcomes.AccessGranted;
            }

            // They have to accept, but cannot sign in yet, so the mail must carry an activation key from IAM.
            // IAM answers on the queue and the post-event handler creates the rows and sends the mail.
            if (NeedsActivationKey(user))
            {
                _logger.LogInformation("User {UserId} is not activated; requesting an activation key from IAM", user.ItemId);
                await RequestInvitationFromIam(user.Email, newEnviroments, forceInvitation: false);
                return InvitationOutcomes.InvitationRequested;
            }

            // They have to accept and can already sign in: no key needed, so blocks-os owns the whole invitation.
            var projectPeoples = BuildProjectPeoples(user, newEnviroments, isInvitationConfirmed: false, existingPeople);

            await _peopleRepository.InsertPeoplesAsync(projectPeoples);
            _logger.LogInformation("Inserted {Count} project people records for user: {UserId}", projectPeoples.Count, user.ItemId);
            invited.Add(InvitedEntry(user, projectPeoples, existingPeople.Count > 0, BlocksContext.GetContext()?.UserId));

            var project = await _peopleRepository.GetProjectByIdAsync(newEnviroments[0].TenantId);

            // One link confirms everything still pending for this person, not just the new rows,
            // so an earlier unaccepted invitation cannot be stranded.
            var projectPeopleIds = projectPeoples
                .Select(x => x.ItemId)
                .Concat(existingPeople.Where(p => !p.IsInvitationConfirmed).Select(p => p.ItemId))
                .ToList();

            var invitationSent = await ProcessInvitation(user, projectPeopleIds, project, string.Empty, null);

            return invitationSent ? InvitationOutcomes.Invited : InvitationOutcomes.InvitationNotSent;
        }

        /// <summary>
        /// What a new membership row that is not an owner's holds in its environment (SPEC37 §6.4): nothing (<c>[]</c>)
        /// while the member access check is on, so the person starts with no console menus until the owner sets them,
        /// and also when they are added to a further environment (their other environments are not copied). While the
        /// check is <c>Off</c> the field stays absent (<c>null</c>), so a later seed still finds the person.
        /// </summary>
        private List<string>? NewMemberFeatureGrants() =>
            (_memberAccessSettings?.Mode ?? MemberAccessMode.Off) == MemberAccessMode.Off ? null : [];

        private List<ProjectPeople> BuildProjectPeoples(User user, List<EnviromentDetails> enviromentDetails, bool isInvitationConfirmed, IEnumerable<ProjectPeople>? existingRows = null)
        {
            // Grants are group-wide but the rows are per-environment, so a row added for a
            // further environment inherits what the member already holds elsewhere in the group.
            // Without this, adding someone to a new environment would leave one row disagreeing
            // with its siblings about what they may do.
            var seededPolicies = SeedPolicies(existingRows);

            return enviromentDetails
                .Select(env => new ProjectPeople
                {
                    ItemId = Guid.NewGuid().ToString(),
                    TenantId = env.TenantId,
                    Email = user.Email,
                    IsInvitationSent = true,
                    IsInvitationConfirmed = isInvitationConfirmed,
                    UserId = user.ItemId,
                    Roles = env.Roles,
                    AccessPolicies = [.. seededPolicies],
                    FeatureGrants = NewMemberFeatureGrants()
                })
                .ToList();
        }

        /// <summary>Union of the grants a member already holds on their rows in this group.</summary>
        private static List<string> SeedPolicies(IEnumerable<ProjectPeople>? existingRows)
        {
            if (existingRows is null) return [];

            return [.. existingRows
                .Where(row => row.AccessPolicies is not null)
                .SelectMany(row => row.AccessPolicies)
                .Where(policy => !string.IsNullOrWhiteSpace(policy))
                .Select(policy => policy.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(policy => policy, StringComparer.Ordinal)];
        }

        /// <summary>An "Invited" entry for the rows just created for one person; the group is set when it is written.</summary>
        private static ProjectAccessAudit InvitedEntry(User user, List<ProjectPeople> createdRows, bool alreadyMember, string? invitedBy) => new()
        {
            Kind = ProjectAccessChangeKinds.Invited,
            UserId = user.ItemId,
            Email = user.Email,
            ChangedBy = string.IsNullOrWhiteSpace(invitedBy) ? null : new ProjectAccessAuditPerson { UserId = invitedBy },
            Environments = [.. createdRows.Select(row => new ProjectAccessAuditEnvironment
            {
                TenantId = row.TenantId,
                After = ProjectAccessAuditRules.Copy(row.FeatureGrants),
            })],
            AlreadyMember = alreadyMember,
        };

        /// <summary>Writes history entries of one project after the change; the history never throws (D3).</summary>
        private Task RecordAsync(List<ProjectAccessAudit> entries, string tenantGroupId)
        {
            if (_accessHistory is null || entries.Count == 0) return Task.CompletedTask;

            foreach (var entry in entries) entry.TenantGroupId = tenantGroupId;
            return _accessHistory.RecordAsync(entries);
        }

        /// <summary>
        /// The history of rows the Worker created for a person who had no usable account (§6.2): "Invited" by the one
        /// who asked for it, and "Added to an environment" when they already held a row of the project. Reading the
        /// project's rows may fail without stopping the invitation.
        /// </summary>
        private async Task RecordInvitedByWorkerAsync(User user, Tenant project, List<ProjectPeople> createdRows, string? requestedBy)
        {
            if (_accessHistory is null || string.IsNullOrWhiteSpace(project.TenantGroupId)) return;

            var alreadyMember = false;
            try
            {
                var groupTenants = await _projectRepository.GetProjectIdsByGroupId(project.TenantGroupId) ?? [];
                var created = createdRows.Select(row => row.ItemId).ToHashSet(StringComparer.Ordinal);
                var rows = groupTenants.Count == 0 ? [] : await _peopleRepository.GetProjectPeoplesAsync(user.ItemId, groupTenants) ?? [];
                alreadyMember = rows.Exists(row => !created.Contains(row.ItemId));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The rows of project {ProjectGroupId} could not be read for the access history", project.TenantGroupId);
            }

            await RecordAsync([InvitedEntry(user, createdRows, alreadyMember, requestedBy)], project.TenantGroupId);
        }

        private ProjectPeople CreateProjectPeople(User user, string tenantId, string email, List<string> roles)
        {
            return new ProjectPeople
            {
                ItemId = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                Email = email,
                IsInvitationSent = true,
                UserId = user.ItemId,
                Roles = roles ?? [],
                FeatureGrants = NewMemberFeatureGrants()
            };
        }

        private static string InvitationRolesCacheKey(string email) => $"invitation-roles:{email.ToLowerInvariant()}";

        /// <summary>
        /// Persists the per-environment roles chosen at invite time so the asynchronous IAM path can set
        /// <see cref="ProjectPeople.Roles"/> the same way <see cref="BuildProjectPeoples"/> does on the sync path.
        /// The IAM round-trip carries only the tenant ids, not the roles, so blocks-os keeps them itself keyed by
        /// the invited address and reads them back in <see cref="SendProjectInvitationToNewUser"/>. A missing or
        /// expired entry falls back to no roles, which is the historical behaviour.
        /// </summary>
        private async Task CacheInvitationRolesAsync(string email, IReadOnlyCollection<EnviromentDetails> environments)
        {
            var rolesByTenant = environments
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.TenantId) && e.Roles is { Count: > 0 })
                .GroupBy(e => e.TenantId)
                .ToDictionary(g => g.Key, g => g.SelectMany(e => e.Roles).Distinct().ToList());

            if (rolesByTenant.Count == 0) return;

            await _cacheClient.AddStringValueAsync(
                InvitationRolesCacheKey(email),
                JsonSerializer.Serialize(rolesByTenant),
                _invitationMessenger.ResolveInvitationLifetimeSeconds(null));
        }

        private async Task<Dictionary<string, List<string>>> GetCachedInvitationRolesAsync(string email)
        {
            var cached = await _cacheClient.GetStringValueAsync(InvitationRolesCacheKey(email));
            if (string.IsNullOrWhiteSpace(cached)) return new Dictionary<string, List<string>>();

            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(cached) ?? new Dictionary<string, List<string>>();
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Failed to parse cached invitation roles for the invited address; falling back to no roles");
                return new Dictionary<string, List<string>>();
            }
        }

        /// <summary>
        /// Hands the invitation to IAM, which creates the account if it is missing and mints an activation key
        /// if the account cannot sign in yet. IAM answers on <see cref="IdentifierConstants.IdentifierQueueName"/>,
        /// where <see cref="SendProjectInvitationToNewUser"/> creates the rows and sends the mail.
        /// </summary>
        private async Task<bool> RequestInvitationFromIam(string? email, IReadOnlyCollection<EnviromentDetails> environments, bool forceInvitation)
        {
            if (string.IsNullOrWhiteSpace(email))
            {
                _logger.LogWarning("RequestInvitationFromIam called with empty email");
                return false;
            }

            try
            {
                var tenantIds = environments
                    .Select(e => e.TenantId)
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct()
                    .ToList();

                // The IAM round-trip does not carry the roles, so keep them on the blocks-os side and apply them
                // when the post-event handler creates the rows.
                await CacheInvitationRolesAsync(email, environments);

                var createUserCommand = new CreateUserByEmailEvent
                {
                    Email = email,
                    EventQueue = IdentifierConstants.IdentifierQueueName,
                    EventType = IdentifierConstants.ProjectPeopleInvitationMailPurpose,
                    TenantId = string.Join(";", tenantIds),
                    ForceInvitation = forceInvitation,
                    ReportFailure = true,
                    RequestedByUserId = BlocksContext.GetContext()?.UserId
                };

                await _invitationMessenger.SendInvitationRequestToIamAsync(createUserCommand);

                _logger.LogInformation("Invitation request sent to IAM for environments: {TenantIds}, ForceInvitation: {ForceInvitation}", LogValue.Clean(string.Join(", ", tenantIds)), forceInvitation);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending invitation request to IAM for {Count} environments", environments.Count);
                throw;
            }
        }

        public async Task<bool> ProcessInvitation(User user, List<string> ids, Tenant project, string activationKey, DateTime? keyExpiresAtUtc)
        {
            if (user == null)
            {
                _logger.LogWarning("ProcessInvitation called with null user");
                return false;
            }

            if (project == null)
            {
                _logger.LogWarning("ProcessInvitation called with null project");
                return false;
            }

            var invitationLifetimeSeconds = _invitationMessenger.ResolveInvitationLifetimeSeconds(keyExpiresAtUtc);

            // The link must never outlive the activation key it carries: confirming against a dead key leaves the
            // person looking like a member while being unable to sign in, and that cannot be undone from the UI.
            if (invitationLifetimeSeconds <= 0)
            {
                _logger.LogError("Activation key for user {UserId} expires at {Expiry}, which has already passed; not sending an invitation",
                    user.ItemId, keyExpiresAtUtc);
                return false;
            }

            try
            {
                var invitationCode = await SendInvitationEmail(user, project);
                _logger.LogInformation("Invitation sent to user {UserId} for project {ProjectName}, valid for {LifetimeSeconds}s",
                    user.ItemId, project.Name, invitationLifetimeSeconds);
                await CacheInvitation(ids, activationKey, invitationCode, user.ItemId, project.TenantGroupId, invitationLifetimeSeconds);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing invitation for user: {UserId}", user.ItemId);
                throw;
            }
        }

        public Task<string> SendInvitationEmail(User user, Tenant project)
            => _invitationMessenger.SendInvitationEmailAsync(user, project);

        private async Task CacheInvitation(List<string> ids, string activationKey, string invitationCode, string userId, string tenantGroupId, int lifetimeSeconds)
        {
            var cacheData = new CacheProjectPeopleInvitation
            {
                ProjectPeopleIds = string.Join(";", ids),
                UserActivationKey = activationKey,
                UserId = userId,
                TenantGroupId = tenantGroupId
            };

            await _cacheClient.AddStringValueAsync(
                invitationCode,
                JsonSerializer.Serialize(cacheData),
                lifetimeSeconds
            );

            _logger.LogInformation("Invitation cached for UserId: {UserId} in TenantGroupId: {TenantGroupId}", userId, tenantGroupId);
        }

        public async Task<BaseResponse> RemoveAccessFromProjectAsync(RemoveAccessRequest request)
        {
            if (request == null || request.TenantIds.Count == 0 || string.IsNullOrWhiteSpace(request.Email))
            {
                _logger.LogWarning("RemoveAccessFromProjectAsync called with invalid request");
                return new BaseResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "invalid_request", "GroupId and Email are required" }
                    }
                };
            }

            request.Email = NormalizeEmail(request.Email);

            var tenants = await _projectRepository.GetProjectIdsByGroupId(request.GroupId);

            if (tenants == null || tenants.Count == 0)
            {
                _logger.LogWarning("No tenants found for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                return new InviteResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.InvalidGroupId, "The given groupId is invalid" }
                        }
                };
            }

            // Ownership is no longer checked here: [ProjectPolicy("people::remove")] on the
            // endpoint does it, before this method is reached.

            try
            {
                request.TenantIds = request.TenantIds.Where(pk => tenants.Contains(pk)).ToList();
                if (request.TenantIds.Count == 0)
                {
                    _logger.LogWarning("No valid project keys found for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                    return new BaseResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.InvalidGroupId, "The given groupId is invalid" }
                        }
                    };
                }
                var existingUsers = await _peopleRepository.GetUsersByEmailAsync(new List<string> { request.Email });
                var user = existingUsers?.FirstOrDefault(u => u.Email == request.Email);

                if (user == null)
                {
                    _logger.LogWarning("No user has the requested address. GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                    return new BaseResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.UserNotFound, $"User with email {request.Email} is not found" }
                        }
                    };
                }

                if (UserAccountStatus.IsDeactivated(user))
                {
                    return InactiveUserResponse(nameof(RemoveAccessFromProjectAsync), request.Email);
                }

                var rowsBefore = await ReadRowsForHistoryAsync(user.ItemId, tenants);
                var result = await _peopleRepository.RemovePeoplesAsync(request.Email, request.TenantIds);

                _logger.LogInformation("Access removed for user: {UserId}, Result: {Result}", user.ItemId, result);

                if (result)
                {
                    await RecordRemovedAsync(user, rowsBefore, request.TenantIds, request.GroupId);
                }

                if (result && _notificationSender is not null)
                {
                    await _notificationSender.SendAsync(new BuiltInNotification
                    {
                        ConfigurationName = BuiltInNotificationNames.ProjectMemberRemoved,
                        Event = "project-member-removed",
                        Title = "Removed from a project",
                        Description = "You no longer have access to one or more environments of a project.",
                        Ids = new Dictionary<string, string?>
                        {
                            ["tenantGroupId"] = request.GroupId,
                            ["projectKeys"] = string.Join(",", request.TenantIds)
                        },
                        UserIds = [user.ItemId]
                    });
                }

                return new RemoveAccessResponse { IsSuccess = result };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing access for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                throw;
            }
        }

        /// <summary>A person's rows in the project before a change, for its history; <c>null</c> when they cannot be read.</summary>
        private async Task<List<ProjectPeople>?> ReadRowsForHistoryAsync(string userId, List<string> tenantIds)
        {
            if (_accessHistory is null) return null;

            try
            {
                return await _peopleRepository.GetProjectPeoplesAsync(userId, tenantIds) ?? [];
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The rows of user {UserId} could not be read for the access history", userId);
                return null;
            }
        }

        /// <summary>"Removed" with what the person had in each removed environment; no row deleted, no entry (C4).</summary>
        private Task RecordRemovedAsync(User user, List<ProjectPeople>? rowsBefore, List<string> removedTenantIds, string tenantGroupId)
        {
            if (rowsBefore is null) return Task.CompletedTask;

            var removed = rowsBefore.Where(row => removedTenantIds.Contains(row.TenantId)).ToList();
            if (removed.Count == 0) return Task.CompletedTask;

            return RecordAsync(
            [
                new ProjectAccessAudit
                {
                    Kind = ProjectAccessChangeKinds.Removed,
                    UserId = user.ItemId,
                    Email = user.Email,
                    ChangedBy = CallerAsChangedBy(),
                    Environments = [.. removed.Select(row => new ProjectAccessAuditEnvironment
                    {
                        TenantId = row.TenantId,
                        Before = ProjectAccessAuditRules.Copy(row.FeatureGrants),
                    })],
                    StillMember = rowsBefore.Exists(row => !removedTenantIds.Contains(row.TenantId)),
                }
            ], tenantGroupId);
        }

        private static ProjectAccessAuditPerson? CallerAsChangedBy()
        {
            var userId = BlocksContext.GetContext()?.UserId;
            return string.IsNullOrWhiteSpace(userId) ? null : new ProjectAccessAuditPerson { UserId = userId };
        }

        public async Task<bool> SendProjectInvitationToNewUser(CreateUserByEmailPostEvent @event)
        {
            if (@event == null)
            {
                _logger.LogWarning("SendProjectInvitationToNewUser called with null event");
                return false;
            }

            // IAM reports a rejected invitation explicitly so it is not lost in silence. A null Success is a
            // legacy success (older IAM only posted back on success); only an explicit false is a reported failure.
            if (@event.Success == false)
            {
                _logger.LogError(
                    "IAM rejected the invitation for UserId: {UserId}. Reason: {FailureReason}",
                    @event.UserId,
                    string.IsNullOrWhiteSpace(@event.FailureReason) ? "(none provided)" : @event.FailureReason);
                await HandleRefusedInvitationAsync(@event);
                return false;
            }

            if (string.IsNullOrWhiteSpace(@event.UserId) || string.IsNullOrWhiteSpace(@event.TenantId))
            {
                _logger.LogWarning("SendProjectInvitationToNewUser called with invalid event");
                return false;
            }

            if (!IsProjectInvitation(@event.EventType))
            {
                _logger.LogInformation("Ignoring CreateUserByEmailPostEvent with unrelated EventType: {EventType}", @event.EventType);
                return false;
            }

            _logger.LogInformation("SendProjectInvitationToNewUser started for UserId: {UserId}", @event.UserId);

            try
            {
                var tenantIds = @event.TenantId.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();

                if (tenantIds.Count == 0)
                {
                    _logger.LogWarning("No valid tenant ids found in event");
                    return false;
                }

                var project = await _peopleRepository.GetProjectByIdAsync(tenantIds[0]);
                if (project == null)
                {
                    _logger.LogWarning("Project not found with ID: {ProjectId}", tenantIds[0]);
                    return false;
                }

                var user = await _peopleRepository.GetUserByIdAsync(@event.UserId);
                if (user == null)
                {
                    _logger.LogWarning("User not found with ID: {UserId}", @event.UserId);
                    return false;
                }

                // The broker may redeliver this event; only create the rows that aren't there yet.
                var existingPeople = await _peopleRepository.GetProjectPeoplesAsync(user.ItemId, tenantIds) ?? new List<ProjectPeople>();
                var existingTenantIds = existingPeople.Select(p => p.TenantId).ToHashSet();

                // The roles chosen at invite time were kept on the blocks-os side (the IAM round-trip drops them),
                // so the rows created here carry the same roles as the synchronous path would.
                var rolesByTenant = await GetCachedInvitationRolesAsync(user.Email);

                var projectPeoples = tenantIds
                    .Where(tenantId => !existingTenantIds.Contains(tenantId))
                    .Select(tenantId => CreateProjectPeople(
                        user,
                        tenantId,
                        user.Email,
                        rolesByTenant.TryGetValue(tenantId, out var roles) ? roles : []))
                    .ToList();

                // Nothing new to create. A resend still has to go out; a redelivery must not.
                if (projectPeoples.Count == 0 && !@event.ForceInvitation)
                {
                    _logger.LogInformation("User {UserId} already has project people records for every requested environment; skipping invitation", user.ItemId);
                    return true;
                }

                if (projectPeoples.Count > 0)
                {
                    await _peopleRepository.InsertPeoplesAsync(projectPeoples);
                    await RecordInvitedByWorkerAsync(user, project, projectPeoples, @event.RequestedByUserId);
                }

                // One link confirms everything still pending for this person, not just the rows created here.
                var projectPeopleIds = projectPeoples
                    .Select(x => x.ItemId)
                    .Concat(existingPeople.Where(p => !p.IsInvitationConfirmed).Select(p => p.ItemId))
                    .ToList();

                var result = await ProcessInvitation(user, projectPeopleIds, project, @event.Key, @event.KeyExpiresAtUtc);

                _logger.LogInformation("Project invitation sent to user {UserId}, Result: {Result}", user.ItemId, result);
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending invitation to new user: {UserId}", @event.UserId);
                throw;
            }
        }

        private static bool IsProjectInvitation(string? eventType) =>
            string.Equals(eventType, IdentifierConstants.ProjectPeopleInvitationMailPurpose, StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, IdentifierConstants.LegacyProjectPeopleInvitationMailPurpose, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// IAM refused an invitation: the roles kept for it are dropped, and the inviter is told in the console's
        /// notifications. An inviter who is not (or no longer) a member of these environments is not told; the owners are.
        /// </summary>
        private async Task HandleRefusedInvitationAsync(CreateUserByEmailPostEvent @event)
        {
            if (!IsProjectInvitation(@event.EventType) || string.IsNullOrWhiteSpace(@event.Email)) return;

            var tenantIds = (@event.TenantId ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct()
                .ToList();

            // The roles are kept per address. A newer invitation of the same person to another project may have
            // replaced them and still need them.
            var cachedRoles = await GetCachedInvitationRolesAsync(@event.Email);
            if (cachedRoles.Count > 0 && cachedRoles.Keys.All(tenantIds.Contains))
            {
                await _cacheClient.RemoveKeyAsync(InvitationRolesCacheKey(@event.Email));
            }

            if (_notificationSender is null) return;

            // Only environments that still exist, of one project: the text names them.
            var environments = new List<Tenant>();
            foreach (var tenantId in tenantIds)
            {
                var environment = await _peopleRepository.GetProjectByIdAsync(tenantId);
                if (environment is not null && (environments.Count == 0 || environment.TenantGroupId == environments[0].TenantGroupId))
                {
                    environments.Add(environment);
                }
            }

            var recipients = await GetRefusedInvitationRecipientsAsync(@event.RequestedByUserId, environments.ConvertAll(e => e.TenantId));
            if (recipients.Count == 0)
            {
                _logger.LogWarning("Nobody to tell about the refused invitation to {TenantIds}", @event.TenantId);
                return;
            }

            await _notificationSender.SendAsync(new BuiltInNotification
            {
                ConfigurationName = BuiltInNotificationNames.ProjectAccessChanged,
                Event = "project-invitation-refused",
                Title = "Invitation not sent",
                Description = $"{@event.Email} could not be invited to {DescribeEnvironments(environments)}. {DescribeRefusal(@event.FailureReason)}",
                IsSuccess = false,
                Ids = new Dictionary<string, string?>
                {
                    ["projectGroupId"] = environments[0].TenantGroupId,
                    ["projectKeys"] = string.Join(",", environments.Select(e => e.TenantId))
                },
                UserIds = recipients
            });
        }

        private async Task<List<string>> GetRefusedInvitationRecipientsAsync(string? inviterUserId, List<string> tenantIds)
        {
            if (tenantIds.Count == 0) return [];

            if (!string.IsNullOrWhiteSpace(inviterUserId))
            {
                var rows = await _peopleRepository.GetProjectPeoplesAsync(inviterUserId, tenantIds) ?? [];
                if (rows.Exists(r => r.IsCreator || r.IsInvitationConfirmed)) return [inviterUserId];
            }

            var owners = new List<string>();
            foreach (var tenantId in tenantIds)
            {
                var owner = await _peopleRepository.GetOwnerUserIdAsync([tenantId]);
                if (!string.IsNullOrWhiteSpace(owner) && !owners.Contains(owner)) owners.Add(owner);
            }

            return owners;
        }

        /// <summary>For example <c>Webshop (dev, stg)</c>.</summary>
        private static string DescribeEnvironments(List<Tenant> environments)
        {
            var name = environments.Select(e => e.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "your project";
            var labels = environments.Select(e => e.Environment).Where(e => !string.IsNullOrWhiteSpace(e)).Distinct().ToList();
            return labels.Count == 0 ? name : $"{name} ({string.Join(", ", labels)})";
        }

        /// <summary>IAM's reason in plain words. A reason this version does not know is not repeated.</summary>
        private static string DescribeRefusal(string? failureReason) => failureReason switch
        {
            "too_many_permissions" => "The new account would get more access than the person who invited them may give.",
            "email_not_allowed" => "This email address is not allowed to have an account.",
            "signup_policy_not_met" => "This email address does not meet the sign-up rules.",
            _ => "The account could not be created."
        };

        /// <summary>
        /// Every project people row of <paramref name="userId"/> that is still awaiting confirmation within
        /// <paramref name="tenantGroupId"/>. Scoped to the group, so confirming one project never confirms another.
        /// Returns nothing for codes cached before these fields existed; those keep their snapshot behaviour.
        /// </summary>
        private async Task<List<string>> GetPendingProjectPeopleIdsAsync(string? userId, string? tenantGroupId)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(tenantGroupId))
            {
                _logger.LogInformation("Invitation cache has no user/group; confirming only the cached project people ids");
                return [];
            }

            var tenants = await _projectRepository.GetProjectIdsByGroupId(tenantGroupId);

            if (tenants == null || tenants.Count == 0)
            {
                _logger.LogWarning("No tenants found for TenantGroupId: {TenantGroupId}", tenantGroupId);
                return [];
            }

            var projectPeoples = await _peopleRepository.GetProjectPeoplesAsync(userId, tenants) ?? new List<ProjectPeople>();

            return projectPeoples
                .Where(p => !p.IsInvitationConfirmed)
                .Select(p => p.ItemId)
                .ToList();
        }

        private async Task<List<ProjectPeople>?> ReadRowsByIdsForHistoryAsync(List<string> ids)
        {
            if (_accessHistory is null) return null;

            try
            {
                return await _peopleRepository.GetProjectPeoplesByIdsAsync(ids) ?? [];
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The invited rows could not be read for the access history");
                return null;
            }
        }

        /// <summary>
        /// "Joined" when at least one pending row was confirmed (a second click confirms nothing and writes nothing),
        /// with the person as the one who made the change.
        /// </summary>
        private Task RecordJoinedAsync(List<ProjectPeople>? rowsBefore, CacheProjectPeopleInvitation invitation)
        {
            var confirmed = (rowsBefore ?? []).Where(row => !row.IsInvitationConfirmed).ToList();
            if (confirmed.Count == 0) return Task.CompletedTask;

            var userId = string.IsNullOrWhiteSpace(invitation.UserId) ? confirmed[0].UserId : invitation.UserId;
            var tenantGroupId = string.IsNullOrWhiteSpace(invitation.TenantGroupId)
                ? _tenants?.GetTenantByID(confirmed[0].TenantId)?.TenantGroupId
                : invitation.TenantGroupId;
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(tenantGroupId)) return Task.CompletedTask;

            return RecordAsync(
            [
                new ProjectAccessAudit
                {
                    Kind = ProjectAccessChangeKinds.Joined,
                    UserId = userId,
                    Email = confirmed.Select(row => row.Email).FirstOrDefault(email => !string.IsNullOrWhiteSpace(email)),
                    ChangedBy = new ProjectAccessAuditPerson { UserId = userId },
                    Environments = [.. confirmed.Select(row => new ProjectAccessAuditEnvironment
                    {
                        TenantId = row.TenantId,
                        Before = ProjectAccessAuditRules.Copy(row.FeatureGrants),
                        After = ProjectAccessAuditRules.Copy(row.FeatureGrants),
                    })],
                }
            ], tenantGroupId);
        }

        public async Task<ConfirmInvitationResponse> ConfirmInvitationAsync(ConfirmInvitationRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Code))
            {
                _logger.LogWarning("ConfirmInvitationAsync called with empty code");
                return new ConfirmInvitationResponse
                {
                    Errors = new Dictionary<string, string>
                    {
                        { "invalid_code", "Invitation code is required" }
                    }
                };
            }

            // The code is a bearer credential; it must never reach the logs. Correlate on the user and group
            // carried in the cache entry instead.
            _logger.LogInformation("ConfirmInvitationAsync started");

            try
            {
                var cachedValue = await _cacheClient.GetStringValueAsync(request.Code);

                if (string.IsNullOrWhiteSpace(cachedValue))
                {
                    _logger.LogWarning("Invitation code not found or expired");
                    return new ConfirmInvitationResponse
                    {
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.CodeExpired, "The invitation code has expired or is invalid" }
                        }
                    };
                }

                var parsedData = JsonSerializer.Deserialize<CacheProjectPeopleInvitation>(cachedValue);

                // An invitation with nothing left to confirm is still valid: someone who accepted but never
                // activated gets a resend purely to carry a fresh activation key. Only a cache entry that
                // identifies neither rows nor a person is unusable.
                if (parsedData == null ||
                    (string.IsNullOrWhiteSpace(parsedData.ProjectPeopleIds) && string.IsNullOrWhiteSpace(parsedData.UserId)))
                {
                    _logger.LogWarning("Invalid cached invitation data");
                    return new ConfirmInvitationResponse
                    {
                        Errors = new Dictionary<string, string>
                        {
                            { "invalid_data", "Invalid invitation data" }
                        }
                    };
                }

                var ids = (parsedData.ProjectPeopleIds ?? string.Empty)
                    .Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .ToList();

                // The cached ids are a snapshot from the moment the mail was sent, so an older link is blind to
                // environments added afterwards. Re-resolve everything still pending for this person in this
                // project group, so whichever link they click confirms the same set.
                var pendingIds = await GetPendingProjectPeopleIdsAsync(parsedData.UserId, parsedData.TenantGroupId);
                ids = ids.Union(pendingIds).ToList();

                var rowsBefore = ids.Count > 0 ? await ReadRowsByIdsForHistoryAsync(ids) : null;

                if (ids.Count > 0)
                {
                    await _peopleRepository.UpdateProjectPeoples(ids);
                    await RecordJoinedAsync(rowsBefore, parsedData);
                }

                await _cacheClient.RemoveKeyAsync(request.Code);

                _logger.LogInformation("Invitation confirmed for UserId: {UserId} in TenantGroupId: {TenantGroupId}. Rows confirmed: {Count}",
                    parsedData.UserId, parsedData.TenantGroupId, ids.Count);

                return new ConfirmInvitationResponse
                {
                    IsSuccess = true,
                    ActivationKey = parsedData.UserActivationKey ?? string.Empty
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error confirming invitation");
                throw;
            }
        }

        public async Task<BaseResponse> ResendInvitationAsync(ResendInvitationRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.GroupId) || string.IsNullOrWhiteSpace(request.Email))
            {
                _logger.LogWarning("ResendInvitationAsync called with invalid request");
                return new BaseResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "invalid_request", "GroupId and Email are required" }
                    }
                };
            }

            request.Email = NormalizeEmail(request.Email);

            _logger.LogInformation("ResendInvitationAsync started for GroupId: {GroupId}",
                LogValue.Clean(request.GroupId));

            try
            {
                var tenants = await _projectRepository.GetProjectIdsByGroupId(request.GroupId);

                if (tenants == null || tenants.Count == 0)
                {
                    _logger.LogWarning("No tenants found for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                    return new BaseResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.InvalidGroupId, "The given groupId is invalid" }
                        }
                    };
                }

                // Ownership is no longer checked here: [ProjectPolicy("people::invite")] on the
                // endpoint does it, before this method is reached.

                var existingUsers = await _peopleRepository.GetUsersByEmailAsync(new List<string> { request.Email });
                var user = existingUsers?.FirstOrDefault(u => u.Email == request.Email);

                if (user == null)
                {
                    _logger.LogWarning("No user has the requested address. GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                    return new BaseResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.UserNotFound, $"User with email {request.Email} is not found" }
                        }
                    };
                }

                if (UserAccountStatus.IsDeactivated(user))
                {
                    return InactiveUserResponse(nameof(ResendInvitationAsync), request.Email);
                }

                var existingPeople = await _peopleRepository.GetProjectPeoplesAsync(user.ItemId, tenants);

                if (existingPeople == null || existingPeople.Count == 0)
                {
                    _logger.LogWarning("No invitations found for user: {UserId}", user.ItemId);
                    return new BaseResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ErrorCodes.InvitationNotFound, $"No invitation found for email {request.Email} with the given groupId" }
                        }
                    };
                }

                // Never activated, so the resent mail has to carry a fresh activation key. Only IAM can mint one:
                // it answers on the queue, and the post-event handler sends the mail.
                if (NeedsActivationKey(user))
                {
                    _logger.LogInformation("User {UserId} is not activated; requesting a fresh activation key from IAM for the resend", user.ItemId);

                    // Preserve the roles already recorded on the existing rows so the resend re-provisions them
                    // consistently rather than dropping them.
                    var resendEnvironments = existingPeople
                        .GroupBy(p => p.TenantId)
                        .Select(g => new EnviromentDetails
                        {
                            TenantId = g.Key,
                            Roles = g.SelectMany(p => p.Roles ?? []).Distinct().ToList()
                        })
                        .ToList();

                    await RequestInvitationFromIam(user.Email, resendEnvironments, forceInvitation: true);

                    return new ResendInvitationResponse { IsSuccess = true };
                }

                var projectPeopleIds = existingPeople.Select(p => p.ItemId).ToList();
                var projectId = existingPeople.First().TenantId;
                var project = await _peopleRepository.GetProjectByIdAsync(projectId);

                if (project == null)
                {
                    _logger.LogWarning("Project not found with ID: {ProjectId}", projectId);
                    return new BaseResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { "project_not_found", "Associated project not found" }
                        }
                    };
                }

                var result = await ProcessInvitation(user, projectPeopleIds, project, string.Empty, null);

                _logger.LogInformation("Invitation resent to user {UserId}, Result: {Result}", user.ItemId, result);

                return new ResendInvitationResponse { IsSuccess = result };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error resending an invitation for GroupId: {GroupId}", LogValue.Clean(request.GroupId));
                throw;
            }
        }

        public async Task<BaseResponse> TransferOwnershipAsync(TransferOwnershipRequest request)
        {
            if(string.IsNullOrWhiteSpace(request.TenantGroupId))
            {
                return new BaseResponse { Errors = new Dictionary<string, string> {{"TenantGroupId", "TenantGroupId is required."}} };
            }

            if(string.IsNullOrWhiteSpace(request.TransferToUserEmail))
            {
                return new BaseResponse { Errors = new Dictionary<string, string> {{"TransferToUserEmail", "TransferToUserEmail is required."}} };
            }

            request.TransferToUserEmail = NormalizeEmail(request.TransferToUserEmail);

            var user = await _peopleRepository.GetUserByEmailAsync(request.TransferToUserEmail);

            if(user == null)
            {
                return new BaseResponse { Errors = new Dictionary<string, string> {{"TransferToUserEmail", "Must be an existing user"}} };
            }

            // Handing a project to a deactivated account would leave it with an owner who cannot sign in.
            if (UserAccountStatus.IsDeactivated(user))
            {
                return InactiveUserResponse(nameof(TransferOwnershipAsync), request.TransferToUserEmail);
            }


            var tenantids = await _projectRepository.GetProjectIdsByGroupId(request.TenantGroupId);
            var bc = BlocksContext.GetContext();

            // The ownership half of this check moved to [ProjectPolicy(OwnerOnly = true)] on the
            // endpoint. Refusing a transfer to yourself is a business rule, not authorization,
            // so it stays here.
            if (user.ItemId == bc.UserId || NormalizeEmail(bc.UserName) == request.TransferToUserEmail)
            {
                return new BaseResponse { Errors = new Dictionary<string, string> { { "own_project", "You are not allowed to transfer ownership of this projects" } } };
            }

            var ownerProjectPeoples = await _peopleRepository.GetProjectPeoplesAsync(bc.UserId, tenantids);

            // The new owner becomes the owner everywhere first, and only then is ownership taken from the old one: a
            // failure in between leaves the project with an owner (two for a moment), never with none.
            List<string> projectPeopleIds = [];

            foreach (var tenantdId in tenantids)
            {
                var projectPeople = await _peopleRepository.GetProjectPeopleByTenantIdAndUserIdAsync(tenantdId, user.ItemId);

                if (projectPeople == null)
                {
                    projectPeople = new ProjectPeople { ItemId = Guid.NewGuid().ToString(), UserId = user.ItemId, TenantId = tenantdId, Email = user?.Email ?? "", IsCreator = true, LastUpdatedDate = DateTime.UtcNow, LastUpdatedBy = bc.UserId, IsInvitationConfirmed = true, IsInvitationSent = true };
                    await _peopleRepository.InsertPeoplesAsync([projectPeople]);
                }
                else
                {
                    projectPeopleIds.Add(projectPeople.ItemId);
                }

                await Task.Run(() => _tenants.UpdateTenantVersionAsync(new TenantCacheUpdateMessage
                {
                    Action = "upsert",
                    TenantId = tenantdId,
                    // The cached tenant holds the plain connection string; broadcast the stored form.
                    Tenant = _connectionProtector.ToStoredCopy(_tenants.GetTenantByID(tenantdId))

                }));
            }

            if (projectPeopleIds.Count > 0)
                await _peopleRepository.UpdateProjectPeopleOwnerShipAsync(projectPeopleIds, true);

            // The old owner keeps working in every environment, as a contributor with full access, until the new
            // owner decides otherwise.
            await _peopleRepository.DemoteOwnerRowsAsync([.. ownerProjectPeoples.Select(p => p.ItemId)]);

            // One entry for the new owner, made by the old one (SPEC38 §6.2).
            await RecordAsync(
            [
                new ProjectAccessAudit
                {
                    Kind = ProjectAccessChangeKinds.OwnershipTransferred,
                    UserId = user.ItemId,
                    Email = user.Email,
                    ChangedBy = string.IsNullOrWhiteSpace(bc.UserId) ? null : new ProjectAccessAuditPerson { UserId = bc.UserId },
                }
            ], request.TenantGroupId);

            if (_notificationSender is not null)
            {
                await _notificationSender.SendAsync(new BuiltInNotification
                {
                    ConfigurationName = BuiltInNotificationNames.ProjectOwnershipTransferred,
                    Event = "project-ownership-transferred",
                    Title = "Project ownership transferred",
                    Description = "The ownership of a project moved to another user.",
                    Ids = new Dictionary<string, string?>
                    {
                        ["tenantGroupId"] = request.TenantGroupId,
                        ["previousOwnerId"] = bc.UserId,
                        ["newOwnerId"] = user.ItemId
                    },
                    UserIds = [bc.UserId, user.ItemId]
                });
            }

            return new BaseResponse { IsSuccess = true };
        }
    }
}
