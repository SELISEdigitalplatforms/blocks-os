using System.Text.RegularExpressions;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.People;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Api.Composition.Logic;

/// <summary>
/// Logic's read of <c>People/Gets</c>, as it was before Phase 5: paging is Skip/Limit on the <c>ProjectPeoples</c> rows, and
/// the search term is any length, a case-insensitive substring of email, first or last name. The one change, for safety: the
/// term is escaped, so a term with regex metacharacters is matched as text (the old code built a pattern from the raw term).
/// The answer is os's response type, whose extra keys (<c>role</c>, <c>accessPolicies</c>) are additive.
/// </summary>
public sealed class LogicPeopleReader
{
    private const string UserCollection = "Users";
    private const string PeopleCollection = "ProjectPeoples";

    private readonly IDbContextProvider _dbContextProvider;
    private readonly ITenants _tenants;
    private readonly LogicProjectReader _projects;

    public LogicPeopleReader(IDbContextProvider dbContextProvider, ITenants tenants, LogicProjectReader projects)
    {
        _dbContextProvider = dbContextProvider;
        _tenants = tenants;
        _projects = projects;
    }

    public async Task<GetPeoplesResponse> GetsAsync(GetPeoplesRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.ProjectGroupId))
        {
            return new GetPeoplesResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string> { { "empty_group_id", "Project groupId is required" } }
            };
        }

        var sharedEnvironments = await _projects.GetSharedEnvironmentsAsync(request.ProjectGroupId);
        if (sharedEnvironments.Count == 0)
        {
            return new GetPeoplesResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string> { { "no_projects", "No projects are shared with user" } }
            };
        }

        var peopleCollection = _dbContextProvider.GetCollection<LogicProjectPeople>(PeopleCollection);
        var userCollection = _dbContextProvider.GetCollection<User>(UserCollection);
        var projectIds = await _projects.GetProjectIdsByGroupIdAsync(request.ProjectGroupId);

        FilterDefinition<LogicProjectPeople> filter = Builders<LogicProjectPeople>.Filter.In("TenantId", projectIds);
        if (request.EnvironmentIds is { Count: > 0 })
        {
            filter &= Builders<LogicProjectPeople>.Filter.In("TenantId", request.EnvironmentIds);
        }

        if (request.IsInvitationConfirmed.HasValue)
        {
            filter &= Builders<LogicProjectPeople>.Filter.Eq(x => x.IsInvitationConfirmed, request.IsInvitationConfirmed.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Filter))
        {
            var regex = new BsonRegularExpression(Regex.Escape(request.Filter), "i");
            var userFilter = Builders<User>.Filter.Or(
                Builders<User>.Filter.Regex(x => x.Email, regex),
                Builders<User>.Filter.Regex(x => x.FirstName, regex),
                Builders<User>.Filter.Regex(x => x.LastName, regex));
            var matchingUserIds = await userCollection.Find(userFilter).Project(x => x.ItemId).ToListAsync();
            filter &= Builders<LogicProjectPeople>.Filter.In(x => x.UserId, matchingUserIds);
        }

        var totalCount = await peopleCollection.CountDocumentsAsync(filter);
        var distinctUsers = await peopleCollection.Distinct(x => x.UserId, filter).ToListAsync();

        var rows = await (await peopleCollection.FindAsync(filter, new FindOptions<LogicProjectPeople>
        {
            Skip = request.PageSize * request.Page,
            Limit = request.PageSize
        })).ToListAsync();

        var users = (await userCollection.Find(Builders<User>.Filter.In(x => x.ItemId, rows.Select(x => x.UserId))).ToListAsync())
            .ToDictionary(x => x.ItemId, x => x);

        // IsVarified is not on the shared User class, but old user documents still store it.
        var userIds = rows.Select(x => x.UserId).ToList();
        var rawUsers = await _dbContextProvider.GetCollection<BsonDocument>(UserCollection)
            .Find(Builders<BsonDocument>.Filter.In("_id", userIds))
            .Project<BsonDocument>(Builders<BsonDocument>.Projection.Include("IsVarified"))
            .ToListAsync();
        var verified = rawUsers
            .Where(d => d.TryGetValue("IsVarified", out var v) && v.IsBoolean && v.AsBoolean)
            .Select(d => d["_id"].AsString)
            .ToHashSet();

        var people = rows.Select(x =>
        {
            var row = new GetProjectPeople
            {
                ItemId = x.ItemId,
                peopleDetails = new PeopleDetails { UserId = x.UserId! },
                TenantId = x.TenantId!,
                IsInvitationSent = x.IsInvitationSent,
                IsInvitationConfirmed = x.IsInvitationConfirmed,
                IsCreator = x.IsCreator,
                Enviroment = _tenants.GetTenantByID(x.TenantId)?.Environment ?? string.Empty,
            };
            if (users.TryGetValue(x.UserId!, out var user))
            {
                row.peopleDetails.Email = user.Email;
                row.peopleDetails.FirstName = user.FirstName;
                row.peopleDetails.LastName = user.LastName;
                row.peopleDetails.Salutation = user.Salutation;
                row.peopleDetails.ProfileImageUrl = user.ProfileImageUrl;
                row.peopleDetails.AllowResendActivation = !user.Active || !verified.Contains(x.UserId!);
            }

            return row;
        }).ToList();

        var userId = BlocksContext.GetContext()?.UserId ?? "";
        var isOwner = await _dbContextProvider.GetCollection<LogicProjectPeople>(PeopleCollection).CountDocumentsAsync(
            Builders<LogicProjectPeople>.Filter.Eq(x => x.UserId, userId)
            & Builders<LogicProjectPeople>.Filter.In(x => x.TenantId, projectIds)
            & Builders<LogicProjectPeople>.Filter.Eq(x => x.IsCreator, true)) > 0;

        return new GetPeoplesResponse
        {
            IsSuccess = true,
            Peoples = people.GroupBy(p => p.peopleDetails).Select(g => new GetPeoples
            {
                peopleDetails = g.Key,
                SharedEnviroments = g.Select(p => new SharedEnviroment
                {
                    ItemId = p.ItemId,
                    TenantId = p.TenantId,
                    IsInvitationSent = p.IsInvitationSent,
                    IsInvitationConfirmed = p.IsInvitationConfirmed,
                    IsCreator = p.IsCreator,
                    Enviroment = p.Enviroment
                }).ToList()
            }).ToList(),
            IsOwner = isOwner,
            TotalCount = totalCount,
            PeoplesTotalCount = distinctUsers.Count
        };
    }
}
