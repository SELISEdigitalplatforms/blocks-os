using FluentAssertions;
using Localization.DomainService.Repositories.Import;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Import;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// Spec F2 (the analysis run claim) and F3 (a failed queue send after the apply) against real MongoDB, with the
    /// fixture of <see cref="UilmImportReviewServiceMongoTests"/>.
    /// </summary>
    public sealed partial class UilmImportReviewServiceMongoTests
    {
        private async Task<List<BsonDocument>> RowsOfReview(string reviewId) =>
            await ReviewRows.Find(new BsonDocument("ReviewId", reviewId)).ToListAsync().ConfigureAwait(false);

        private async Task<BsonDocument> StoredReview(string reviewId) =>
            await Reviews.Find(new BsonDocument("_id", reviewId)).SingleAsync().ConfigureAwait(false);

        private async Task<long> PageTotal(string reviewId)
        {
            var outcome = await _service.GetReviewKeysAsync(new UilmImportReviewKeysRequest { ReviewId = reviewId, Page = 1, PageSize = 50 }).ConfigureAwait(false);
            outcome.StatusCode.Should().Be(200);
            return outcome.Response.TotalCount;
        }

        // ---------------------------------------------------------------- F2

        [Fact]
        public async Task F2_H6_one_analysis_leaves_one_set_of_rows_tagged_with_its_run()
        {
            Upload("f1", "keys.json", _example1);

            var review = await Preview();

            var stored = await StoredReview(review.ReviewId!);
            var runId = stored["AnalysisRunId"].AsString;
            runId.Should().MatchRegex("^[0-9a-f]{32}$");
            var rows = await RowsOfReview(review.ReviewId!);
            rows.Should().HaveCount(3).And.OnlyContain(r => r["RunId"].AsString == runId);
            rows.Select(r => r["RowIndex"].AsInt32).Should().OnlyHaveUniqueItems();
        }

        [Fact]
        public async Task F2_H7_C4_the_same_analysis_delivered_twice_at_once_keeps_one_set_of_rows()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            var message = _analyses.Single();

            await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => _analysis.AnalyseAsync(message))));

            var status = (await Status(started.ReviewId!)).Response;
            status.Status.Should().Be(UilmImportReviewStatus.Ready);
            var runId = (await StoredReview(started.ReviewId!))["AnalysisRunId"].AsString;
            var rows = await RowsOfReview(started.ReviewId!);
            rows.Should().HaveCount(3).And.OnlyContain(r => r["RunId"].AsString == runId);
            (await PageTotal(started.ReviewId!)).Should().Be(3);
            status.Summary!.TotalKeys.Should().Be(3);
        }

        [Fact]
        public async Task F2_C4_a_redelivery_after_the_review_is_ready_changes_nothing()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            var before = await StoredReview(review.ReviewId!);

            await Analyse(review.ReviewId!);

            (await StoredReview(review.ReviewId!)).Should().BeEquivalentTo(before);
            (await RowsOfReview(review.ReviewId!)).Should().HaveCount(3);
        }

        [Fact]
        public async Task F2_C5_a_run_that_lost_its_claim_neither_marks_the_review_nor_deletes_the_winner_s_rows()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            (await _reviewRepository.TryClaimAnalysisAsync(started.ReviewId!, "loser")).Should().BeTrue();
            await ReviewRows.InsertOneAsync(new BsonDocument
            {
                { "ReviewId", started.ReviewId }, { "RowIndex", 0 }, { "RunId", "loser" }, { "Status", "new" },
                { "ModuleName", "web" }, { "KeyName", "loser.key" }, { "ExpiresAt", DateTime.UtcNow.AddHours(1) },
            });

            await Analyse(started.ReviewId!);
            var winner = (await StoredReview(started.ReviewId!))["AnalysisRunId"].AsString;
            // The loser finishes late: its mark is refused, and it may only delete its own rows.
            (await _reviewRepository.TryMarkFailedAsync(started.ReviewId!, "IMPORT_FAILED", null, DateTime.UtcNow, DateTime.UtcNow.AddHours(1), "loser")).Should().BeFalse();
            (await _reviewRepository.IsAnalysingAsync(started.ReviewId!, "loser")).Should().BeFalse();
            await _reviewRepository.DeleteRunRowsAsync(started.ReviewId!, "loser");

            winner.Should().NotBe("loser");
            (await Status(started.ReviewId!)).Response.Status.Should().Be(UilmImportReviewStatus.Ready);
            (await RowsOfReview(started.ReviewId!)).Should().HaveCount(3).And.OnlyContain(r => r["RunId"].AsString == winner);
        }

        [Fact]
        public async Task F2_C5_rows_a_losing_run_inserts_after_the_winner_finished_are_never_read()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            var rows = Enumerable.Range(0, 5).Select(i => new BsonDocument
            {
                { "ReviewId", review.ReviewId }, { "RowIndex", i }, { "RunId", "late" }, { "Status", "new" },
                { "ModuleName", "web" }, { "KeyName", "late." + i }, { "ExpiresAt", DateTime.UtcNow.AddHours(1) },
            });
            await ReviewRows.InsertManyAsync(rows);

            (await PageTotal(review.ReviewId!)).Should().Be(3);
            var apply = await _service.ApplyAsync(Apply(review));

            apply.StatusCode.Should().Be(200, "the fingerprint is computed over the winner's rows only");
        }

        [Fact]
        public async Task F2_C6_rows_of_a_run_before_this_release_are_removed_by_the_next_analysis()
        {
            Upload("f1", "keys.json", _example1);
            var started = await Start();
            await ReviewRows.InsertManyAsync(Enumerable.Range(0, 2).Select(i => new BsonDocument
            {
                { "ReviewId", started.ReviewId }, { "RowIndex", i }, { "Status", "new" },
                { "ModuleName", "web" }, { "KeyName", "legacy." + i }, { "ExpiresAt", DateTime.UtcNow.AddHours(1) },
            }));

            await Analyse(started.ReviewId!);

            var rows = await RowsOfReview(started.ReviewId!);
            rows.Should().HaveCount(3).And.OnlyContain(r => r.Contains("RunId"));
            (await PageTotal(started.ReviewId!)).Should().Be(3);
        }

        [Fact]
        public async Task F2_C6_a_review_made_ready_before_this_release_is_read_and_applied_as_before()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            await Reviews.UpdateOneAsync(new BsonDocument("_id", review.ReviewId), new BsonDocument("$unset", new BsonDocument("AnalysisRunId", "")));
            await ReviewRows.UpdateManyAsync(new BsonDocument("ReviewId", review.ReviewId), new BsonDocument("$unset", new BsonDocument("RunId", "")));

            (await PageTotal(review.ReviewId!)).Should().Be(3);
            var apply = await _service.ApplyAsync(Apply(review));

            apply.StatusCode.Should().Be(200);
        }

        [Fact]
        public async Task F2_C7_the_run_index_is_built_over_rows_without_a_run_and_refuses_a_duplicate_row_of_one_run()
        {
            await ReviewRows.InsertManyAsync(Enumerable.Range(0, 2).Select(_ => new BsonDocument
            {
                { "ReviewId", "legacy" }, { "RowIndex", 0 }, { "Status", "new" }, { "ModuleName", "web" }, { "KeyName", "k" }, { "ExpiresAt", DateTime.UtcNow.AddHours(1) },
            }));

            await UilmImportReviewRepository.CreateIndexesAsync(_database, CancellationToken.None);
            await UilmImportReviewRepository.CreateIndexesAsync(_database, CancellationToken.None);

            var index = (await (await ReviewRows.Indexes.ListAsync()).ToListAsync()).Single(i => i["name"] == UilmImportReviewRepository.RunRowIndexName);
            index["unique"].AsBoolean.Should().BeTrue();
            index["partialFilterExpression"].ToJson().Should().Contain("RunId");
            var row = new BsonDocument { { "ReviewId", "r" }, { "RunId", "a" }, { "RowIndex", 1 }, { "Status", "new" }, { "ModuleName", "web" }, { "KeyName", "k" } };
            await ReviewRows.InsertOneAsync(row.DeepClone().AsBsonDocument);
            await FluentActions.Awaiting(() => ReviewRows.InsertOneAsync(row.DeepClone().AsBsonDocument)).Should().ThrowAsync<MongoWriteException>();
            await ReviewRows.InsertOneAsync(row.DeepClone().AsBsonDocument.Set("RunId", "b"));
        }

        // ---------------------------------------------------------------- F3

        [Fact]
        public async Task F3_H8_C8_a_failed_queue_send_is_503_queue_failed_the_review_is_open_again_and_a_retry_applies()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            var expiresAt = (await StoredReview(review.ReviewId!))["ExpiresAt"].ToUniversalTime();
            var sends = 0;
            _keyManagement.Setup(k => k.SendUilmImportEvent(It.IsAny<UilmImportRequest>()))
                .Callback<UilmImportRequest>(r => { lock (_queued) _queued.Add(r); })
                .Returns(() => ++sends == 1 ? Task.FromException(new InvalidOperationException("bus down")) : Task.CompletedTask);

            var failed = await _service.ApplyAsync(Apply(review));

            (failed.StatusCode, Code(failed.Response)).Should().Be((503, "QUEUE_FAILED"));
            var stored = await StoredReview(review.ReviewId!);
            stored.GetValue("AppliedAt", BsonNull.Value).IsBsonNull.Should().BeTrue();
            stored["ExpiresAt"].ToUniversalTime().Should().Be(expiresAt);
            (await _service.GetOpenReviewAsync()).Response.ReviewId.Should().Be(review.ReviewId);

            var retry = await _service.ApplyAsync(Apply(review));

            retry.StatusCode.Should().Be(200);
            (await StoredReview(review.ReviewId!))["AppliedAt"].IsBsonNull.Should().BeFalse();
            _queued.Should().HaveCount(2);
        }

        [Fact]
        public async Task F3_C8_the_undo_never_clears_a_mark_another_apply_made()
        {
            Upload("f1", "keys.json", _example1);
            var review = await Preview();
            var mine = DateTime.UtcNow.AddSeconds(-5);
            var theirs = DateTime.UtcNow;
            var expiresAt = (await StoredReview(review.ReviewId!))["ExpiresAt"].ToUniversalTime();
            (await _reviewRepository.MarkAppliedAsync(review.ReviewId!, _user, theirs)).Should().BeTrue();

            var cleared = await _reviewRepository.TryClearAppliedAsync(review.ReviewId!, _user, mine, expiresAt);

            cleared.Should().BeFalse();
            var stored = await StoredReview(review.ReviewId!);
            stored["AppliedAt"].ToUniversalTime().Should().BeCloseTo(theirs, TimeSpan.FromMilliseconds(1));
            (await _reviewRepository.TryClearAppliedAsync(review.ReviewId!, _user, stored["AppliedAt"].ToUniversalTime(), expiresAt)).Should().BeTrue();
        }
    }
}
