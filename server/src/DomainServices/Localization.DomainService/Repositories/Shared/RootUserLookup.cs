using Blocks.Genesis;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// Reads people from the root tenant's <c>Users</c> collection (database of the <c>RootTenantId</c> setting),
    /// so timelines and histories can show a name for a stored user id. Shared by the key timeline and the glossary
    /// history.
    /// </summary>
    public sealed class RootUserLookup
    {
        private const string _usersCollectionName = "Users";

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IConfiguration _configuration;

        public RootUserLookup(IDbContextProvider dbContextProvider, IConfiguration configuration)
        {
            _dbContextProvider = dbContextProvider;
            _configuration = configuration;
        }

        /// <summary>The users with these ids, by id (one $in read; none when there is no id). Missing users are omitted.</summary>
        public async Task<Dictionary<string, User>> GetUsersAsync(IEnumerable<string?> userIds)
        {
            var validUserIds = userIds.Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct().ToList();
            if (validUserIds.Count == 0) return new Dictionary<string, User>();

            var rootTenantId = _configuration["RootTenantId"];
            var rootDB = _dbContextProvider.GetDatabase(rootTenantId!);
            var usersCollection = rootDB.GetCollection<User>(_usersCollectionName);
            var userFilter = Builders<User>.Filter.In(u => u.ItemId, validUserIds);
            var users = await usersCollection.Find(userFilter).ToListAsync().ConfigureAwait(false);

            return users.ToDictionary(u => u.ItemId, u => u);
        }

        /// <summary>
        /// "First Last" when either is set, else the email, else the user id. Null when the user is unknown.
        /// </summary>
        public static string? DisplayName(User? user, string? userId)
        {
            if (user == null) return null;
            if (!string.IsNullOrEmpty(user.FirstName) || !string.IsNullOrEmpty(user.LastName))
                return $"{user.FirstName ?? ""} {user.LastName ?? ""}".Trim();
            if (!string.IsNullOrEmpty(user.Email)) return user.Email;
            return userId;
        }
    }
}
