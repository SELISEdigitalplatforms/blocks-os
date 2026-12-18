using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Identifier.DomainService.Projects
{
    /// <summary>
    /// Gives a new project the mail configurations of the seed DB (<c>BlocksConfiguration</c>) without any of their
    /// transport or credential: only the fields a project may see (<see cref="MailConfigurationSeedCopier.CopiedFields"/>).
    /// The platform record (<c>IsDefault</c>) sends with the root tenant's record and credential, which the mail sender
    /// reads at send time (Mail.DomainService <c>PlatformMailConfigurationSource</c>); nothing of the platform account is
    /// written to the project's database or secret store.
    /// </summary>
    /// <remarks>
    /// Same <c>_id</c> as the seed: the copied <c>EmailTemplates</c> point at it. A document the project already has is
    /// left as it is, so a retry after a crash makes no duplicate.
    /// </remarks>
    public interface IMailConfigurationSeedCopier
    {
        Task CopyAsync(IMongoDatabase seedDb, IMongoDatabase projectDb, string projectTenantId, string? createdBy);
    }

    public sealed class MailConfigurationSeedCopier : IMailConfigurationSeedCopier
    {
        public const string CollectionName = "MailServerConfigurations";

        /// <summary>
        /// The only seed fields a project gets: identity, sender, flags and the entity fields. Everything else — host,
        /// port, user, password and its reference, the OAuth tenant, client and client secret reference, mailbox and
        /// transport options — stays in the root tenant. An allow-list, so a field added to the record later is not
        /// copied until someone decides it is safe.
        /// </summary>
        public static readonly IReadOnlySet<string> CopiedFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "_id", "_t", "Name", "SenderName", "SenderAddress",
            "IsDefault", "IsInbound", "Provider", "AuthenticationType", "SecurityMode",
            "IsOrganizationDefault", "IsProjectFallback", "DefaultForOrganizationIds",
            "CreatedDate", "LastUpdatedDate", "Language", "OrganizationId", "Tags",
            "Create", "Read", "Update", "Delete",
        };

        private readonly ILogger<MailConfigurationSeedCopier> _logger;

        public MailConfigurationSeedCopier(ILogger<MailConfigurationSeedCopier>? logger = null)
        {
            _logger = logger ?? NullLogger<MailConfigurationSeedCopier>.Instance;
        }

        public async Task CopyAsync(IMongoDatabase seedDb, IMongoDatabase projectDb, string projectTenantId, string? createdBy)
        {
            var seedDocuments = await seedDb.GetCollection<BsonDocument>(CollectionName)
                .Find(FilterDefinition<BsonDocument>.Empty)
                .ToListAsync();
            if (seedDocuments.Count == 0)
                return;

            var target = projectDb.GetCollection<BsonDocument>(CollectionName);
            var existingIds = (await target
                    .Find(Builders<BsonDocument>.Filter.In("_id", seedDocuments.Select(d => d["_id"])))
                    .Project(Builders<BsonDocument>.Projection.Include("_id"))
                    .ToListAsync())
                .Select(d => d["_id"])
                .ToHashSet();

            var copied = new List<string>();
            var skipped = new List<string>();
            foreach (var seed in seedDocuments)
            {
                var id = seed["_id"].ToString()!;
                if (existingIds.Contains(seed["_id"]))
                {
                    skipped.Add(id);
                    continue;
                }

                try
                {
                    await target.InsertOneAsync(ProjectCopy(seed, createdBy));
                    copied.Add(id);
                }
                catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
                {
                    // A parallel run copied it first: keep that document.
                    skipped.Add(id);
                }
            }

            _logger.LogInformation(
                "[mail-config] seed-copy tenant={TenantId} copied={Copied} skipped={Skipped} (no transport or credential copied; the platform record sends with the root tenant's)",
                projectTenantId, string.Join(",", copied), string.Join(",", skipped));
        }

        /// <summary>The seed document reduced to <see cref="CopiedFields"/>, owned by the project's creator.</summary>
        public static BsonDocument ProjectCopy(BsonDocument seed, string? createdBy)
        {
            ArgumentNullException.ThrowIfNull(seed);
            var copy = new BsonDocument(seed.Elements.Where(e => CopiedFields.Contains(e.Name)));
            copy["CreatedBy"] = (BsonValue?)createdBy ?? BsonNull.Value;
            copy["LastUpdatedBy"] = (BsonValue?)createdBy ?? BsonNull.Value;
            return copy;
        }
    }
}
