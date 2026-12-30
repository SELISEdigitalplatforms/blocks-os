using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Globalization;
using Blocks.Genesis.Entities.Logic;

namespace Configuration.DomainService.Mail.Mailbox.Services
{
    public class MailboxRepository : IMailboxRepository
    {
        private const string LastAccumulator = "$last";
        private const string Cond = "$cond";
        private const string MaxAccumulator = "$max";
        private const string AttemptRank = "_attemptRank";
        private const string StatusRank = "_statusRank";
        private const string AttemptPrefix = "_attempt";
        internal const int ListPreviewLength = 200;

        /// <summary>
        /// A mail's group key: its mail id when a row has one (the attempt row and the SES rows that carry
        /// <c>X-Blocks-Mail-Id</c>), otherwise its message id, so rows written before it group as they always did.
        /// </summary>
        private static readonly BsonDocument GroupKey =
            new("$ifNull", new BsonArray { $"${nameof(MailBoxEntity.MailId)}", $"${nameof(MailBoxEntity.MessageId)}" });

        /// <summary>The attempt row is the one whose id is its mail id; SES rows have their own ids, older rows no mail id.</summary>
        private static readonly BsonDocument IsAttemptRow =
            new("$eq", new BsonArray { "$_id", $"${nameof(MailBoxEntity.MailId)}" });

        private static readonly BsonDocument IsSentRow =
            new("$eq", new BsonArray { $"${nameof(MailBoxEntity.Status)}", nameof(MailStatus.Sent) });

        /// <summary>
        /// Metadata the attempt row's value wins for, with the fallback a group without an attempt row keeps: the
        /// newest row's value (<c>$last</c>), the largest (<c>$max</c>) or none.
        /// </summary>
        private static readonly (string Field, string? Fallback)[] AttemptMetadata =
        [
            (nameof(MailBoxEntity.Subject), LastAccumulator),
            (nameof(MailBoxEntity.From), LastAccumulator),
            (nameof(MailBoxEntity.To), LastAccumulator),
            (nameof(MailBoxEntity.MailId), MaxAccumulator),
            (nameof(MailBoxEntity.FailureCode), null),
            (nameof(MailBoxEntity.Purpose), null),
            (nameof(MailBoxEntity.Provider), null),
        ];
        private readonly IDbContextProvider _dbContextProvider;

        public MailboxRepository(IDbContextProvider dbContextProvider)
        {
            _dbContextProvider = dbContextProvider;
        }

        public async Task<(List<MailBoxEntityResponse> Mails, long TotalCount)> GetMailBoxAggregatedMailsAsync(GetMailBoxMailsRequest request)
        {
            var dbContext = _dbContextProvider.GetDatabase();
            var collection = dbContext.GetCollection<MailBoxEntity>($"{nameof(MailBoxEntity)}s");

            var groupBy = new BsonDocument
            {
                { "_id", GroupKey },
                {
                    nameof(MailBoxEntityResponse.Timeline),
                    new BsonDocument
                    {
                        {
                            "$push",
                            new BsonDocument
                            {
                                { nameof(MailBoxEntityResponse.Status), $"${nameof(MailBoxEntity.Status)}" },
                                { nameof(MailBoxEntityResponse.Date), $"${nameof(MailBoxEntity.Date)}" }
                            }
                        }
                    }
                },
                { nameof(MailBoxEntityResponse.Status), new BsonDocument { { LastAccumulator, $"${nameof(MailBoxEntity.Status)}" } } },
                { nameof(MailBoxEntityResponse.ItemId), new BsonDocument { { LastAccumulator, "$_id" } } },
                { nameof(MailBoxEntityResponse.Date), new BsonDocument { { LastAccumulator, $"${nameof(MailBoxEntity.Date)}" } } },
                { nameof(MailBoxEntityResponse.Body), new BsonDocument { { LastAccumulator, $"${nameof(MailBoxEntity.Body)}" } } },
                { nameof(MailBoxEntityResponse.Error), new BsonDocument { { LastAccumulator, $"${nameof(MailBoxEntity.Error)}" } } },
                { nameof(MailBoxEntityResponse.IsInbound), new BsonDocument { { LastAccumulator, $"${nameof(MailBoxEntity.IsInbound)}" } } },
                // $max rather than $last: it skips missing and null values and ranks "" lowest, so a
                // group keeps the configuration any of its rows names, whichever row is newest.
                { nameof(MailBoxEntityResponse.MailServerConfigurationId), new BsonDocument { { MaxAccumulator, $"${nameof(MailBoxEntity.MailServerConfigurationId)}" } } },
            };

            // The attempt row's metadata wins over the SES rows' (an encoded subject, a display-name sender, one
            // recipient): $max over its value only, resolved against the fallback right after the group.
            var resolveMetadata = new BsonDocument();
            foreach (var (field, fallback) in AttemptMetadata)
            {
                groupBy.Add(AttemptPrefix + field, new BsonDocument(MaxAccumulator,
                    new BsonDocument(Cond, new BsonArray { IsAttemptRow, $"${field}", BsonNull.Value })));
                if (fallback is null)
                {
                    resolveMetadata.Add(field, $"${AttemptPrefix}{field}");
                    continue;
                }

                groupBy.Add(field, new BsonDocument(fallback, $"${field}"));
                resolveMetadata.Add(field, new BsonDocument("$ifNull", new BsonArray { $"${AttemptPrefix}{field}", $"${field}" }));
            }

            var projection = new BsonDocument
            {
                { "_id", $"${nameof(MailBoxEntityResponse.ItemId)}" },
                { nameof(MailBoxEntity.MessageId), "$_id" },
                { nameof(MailBoxEntityResponse.Timeline), 1 },
                { nameof(MailBoxEntityResponse.Status), 1 },
                { nameof(MailBoxEntityResponse.Date), 1 },
                { nameof(MailBoxEntityResponse.From), 1 },
                { nameof(MailBoxEntityResponse.To), 1 },
                { nameof(MailBoxEntityResponse.Subject), 1 },
                // A list row shows a one-line preview, so it carries the start of the body and not
                // the stored MIME — which can run to megabytes per message, for every row on the page.
                // The details read returns both in full.
                {
                    nameof(MailBoxEntityResponse.Body),
                    new BsonDocument("$substrCP", new BsonArray
                    {
                        new BsonDocument("$ifNull", new BsonArray { $"${nameof(MailBoxEntityResponse.Body)}", string.Empty }),
                        0,
                        ListPreviewLength
                    })
                },
                { nameof(MailBoxEntityResponse.Error), 1 },
                { nameof(MailBoxEntityResponse.IsInbound), 1 },
                { nameof(MailBoxEntityResponse.MailServerConfigurationId), 1 },
                { nameof(MailBoxEntityResponse.MailId), 1 },
                { nameof(MailBoxEntityResponse.FailureCode), 1 },
                { nameof(MailBoxEntityResponse.Purpose), 1 },
                { nameof(MailBoxEntityResponse.Provider), 1 },
            };

            var typeMatch = new BsonDocument();
            if (request.IsInbound.HasValue)
            {
                typeMatch.Add(nameof(MailBoxEntity.IsInbound), request.IsInbound.Value);
            }

            var match = new BsonDocument();
            // After the group, so SES rows without a configuration stay in the group of the attempt row that has one.
            if (!string.IsNullOrWhiteSpace(request.MailServerConfigurationId))
            {
                match.Add(nameof(MailBoxEntityResponse.MailServerConfigurationId), request.MailServerConfigurationId);
            }

            if (!string.IsNullOrEmpty(request.Status) &&
                Enum.TryParse<MailStatus>(request.Status, true, out var status))
            {
                match.Add(nameof(MailBoxEntityResponse.Status), status.ToString());
            }

            var dateFilter = new BsonDocument();
            if (!string.IsNullOrWhiteSpace(request.SendDateRange?.StartDate) &&
                DateTime.TryParse(request.SendDateRange.StartDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var startDate))
            {
                dateFilter.Add("$gt", startDate);
            }

            if (!string.IsNullOrWhiteSpace(request.SendDateRange?.EndDate) &&
                DateTime.TryParse(request.SendDateRange.EndDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate))
            {
                dateFilter.Add("$lte", endDate);
            }

            if (dateFilter.ElementCount > 0)
            {
                match.Add(nameof(MailBoxEntityResponse.Date), dateFilter);
            }

            if (!string.IsNullOrEmpty(request.SearchText))
            {
                var searchText = new BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(request.SearchText), "i");
                var orConditions = new BsonArray
                {
                    new BsonDocument(nameof(MailBoxEntityResponse.Subject), searchText),
                    new BsonDocument(nameof(MailBoxEntityResponse.From), searchText),
                    new BsonDocument(nameof(MailBoxEntityResponse.To), searchText)
                };
                match.Add("$or", orConditions);
            }

            // The attempt row sorts first in its group, whatever its date, so $last gives the newest SES row's status
            // when the mail has SES rows, and the attempt row's otherwise. Between rows of one date a Sent row sorts
            // first, as in the detail read, so an SES Delivery that carries the accept time still wins over its Send.
            var baseAggregate = collection.Aggregate()
                .Match(typeMatch)
                .AppendStage<MailBoxEntity>(new BsonDocument("$addFields", new BsonDocument
                {
                    { AttemptRank, new BsonDocument(Cond, new BsonArray { IsAttemptRow, 0, 1 }) },
                    { StatusRank, new BsonDocument(Cond, new BsonArray { IsSentRow, 0, 1 }) },
                }))
                .Sort(new BsonDocument { { AttemptRank, 1 }, { nameof(MailBoxEntity.Date), 1 }, { StatusRank, 1 } })
                .Group(groupBy)
                .AppendStage<BsonDocument>(new BsonDocument("$addFields", resolveMetadata))
                .Match(match)
                .Sort(new BsonDocument(nameof(MailBoxEntityResponse.Date), -1));

            var countResult = await baseAggregate.Count().FirstOrDefaultAsync();
            var totalCount = countResult?.Count ?? 0;
            var pageSize = request.PageSize <= 0 ? 10 : request.PageSize;
            // 1-based (story #373): page n skips n-1 pages, as a long so a far page cannot overflow. MailboxService
            // refuses a page below 1, so one here is page 1.
            var skip = ((long)Math.Max(request.PageNumber, 1) - 1) * pageSize;

            var mails = await baseAggregate
                .Project<MailBoxEntityResponse>(projection)
                .Skip(skip)
                .Limit(pageSize)
                .ToListAsync();

            return (mails, totalCount);
        }

        /// <summary>The group key of the row: its mail id when it has one, so any row of a mail opens the whole mail.</summary>
        public async Task<string?> GetMessageIdByItemIdAsync(string itemId)
        {
            var dbContext = _dbContextProvider.GetDatabase();
            var collection = dbContext.GetCollection<MailBoxEntity>($"{nameof(MailBoxEntity)}s");
            var filter = Builders<MailBoxEntity>.Filter.Eq(x => x.ItemId, itemId);

            var row = await collection.Find(filter)
                .Project(x => new { x.MailId, x.MessageId })
                .FirstOrDefaultAsync();
            return string.IsNullOrEmpty(row?.MailId) ? row?.MessageId : row.MailId;
        }

        public async Task<MailBoxEntity?> GetMailBoxMailAsync(string messageId)
        {
            var dbContext = _dbContextProvider.GetDatabase();
            var collection = dbContext.GetCollection<MailBoxEntity>($"{nameof(MailBoxEntity)}s");
            // A mail id or a message id: the mail id finds the attempt row and the SES rows that carry it.
            var filter = Builders<MailBoxEntity>.Filter.Or(
                Builders<MailBoxEntity>.Filter.Eq(x => x.MessageId, messageId),
                Builders<MailBoxEntity>.Filter.Eq(x => x.MailId, messageId));
            // Every status row of the mail, but never its stored MIME: that is read once, from one
            // row, by GetRawMimeAsync.
            var entities = await collection.Find(filter)
                .Project<MailBoxEntity>(Builders<MailBoxEntity>.Projection.Exclude(x => x.RawMime))
                .ToListAsync()
                .ConfigureAwait(false);

            if (entities.Count == 0)
            {
                return null;
            }

            // The attempt row only when the mail has no other row: its date is the send's outcome,
            // which can be newer than an SES status it must not hide.
            var latestEntity = entities
                .OrderByDescending(x => !IsAttempt(x))
                .ThenByDescending(x => x.Date)
                .ThenByDescending(x => x.Status != MailStatus.Sent)
                .First();

            var attempt = entities.FirstOrDefault(IsAttempt);
            if (attempt is not null && !ReferenceEquals(attempt, latestEntity))
            {
                CopyAttemptMetadata(attempt, latestEntity);
            }

            if (string.IsNullOrEmpty(latestEntity.Body))
            {
                var sentEntity = entities.FirstOrDefault(x => x.Status == MailStatus.Sent && !string.IsNullOrEmpty(x.Body));
                if (sentEntity != null)
                {
                    latestEntity.Body = sentEntity.Body;
                }
            }

            return latestEntity;
        }

        private static bool IsAttempt(MailBoxEntity row) =>
            !string.IsNullOrEmpty(row.MailId) && row.ItemId == row.MailId;

        /// <summary>
        /// What the send knew, on the row shown: the attempt row's metadata wins, as in the list; the
        /// status, date and error stay those of the newer SES row.
        /// </summary>
        private static void CopyAttemptMetadata(MailBoxEntity attempt, MailBoxEntity shown)
        {
            shown.MailId = attempt.MailId;
            shown.Purpose = attempt.Purpose;
            shown.Language = attempt.Language;
            shown.Provider = attempt.Provider;
            shown.FailureCode = attempt.FailureCode;
            shown.CorrelationId = attempt.CorrelationId;
            shown.IsTestMail = attempt.IsTestMail;
            // As in the list ($ifNull): an attempt row without a value keeps the SES row's one.
            shown.MailServerConfigurationId = attempt.MailServerConfigurationId ?? shown.MailServerConfigurationId;
            shown.Subject = attempt.Subject ?? shown.Subject;
            shown.From = attempt.From ?? shown.From;
            shown.To = attempt.To ?? shown.To;
        }

        public async Task<MailBoxRawMime?> GetRawMimeAsync(string messageId, int? maxLength)
        {
            var dbContext = _dbContextProvider.GetDatabase()
                ?? throw new InvalidOperationException("No tenant database in the request context.");
            var collection = dbContext.GetCollection<MailBoxEntity>($"{nameof(MailBoxEntity)}s");
            var rawMime = $"${nameof(MailBoxEntity.RawMime)}";
            var length = new BsonDocument("$strLenCP", rawMime);

            // Above the cap the string stays in MongoDB: only its length reaches the API.
            BsonValue projectedRawMime = maxLength is null
                ? rawMime
                : new BsonDocument(Cond, new BsonArray
                {
                    new BsonDocument("$lte", new BsonArray { length, maxLength.Value }),
                    rawMime,
                    BsonNull.Value
                });

            var stages = new[]
            {
                new BsonDocument("$match", new BsonDocument
                {
                    { nameof(MailBoxEntity.MessageId), messageId },
                    { nameof(MailBoxEntity.RawMime), new BsonDocument { { "$type", "string" }, { "$ne", string.Empty } } }
                }),
                // Newest first; _id breaks a tie between duplicate inbound rows deterministically.
                new BsonDocument("$sort", new BsonDocument { { nameof(MailBoxEntity.Date), -1 }, { "_id", 1 } }),
                new BsonDocument("$limit", 1),
                new BsonDocument("$project", new BsonDocument
                {
                    { "_id", 0 },
                    { nameof(MailBoxRawMime.Length), length },
                    { nameof(MailBoxRawMime.RawMime), projectedRawMime }
                })
            };

            using var cursor = await collection
                .AggregateAsync(PipelineDefinition<MailBoxEntity, MailBoxRawMime>.Create(stages))
                .ConfigureAwait(false);
            return await cursor.FirstOrDefaultAsync().ConfigureAwait(false);
        }
    }
}
