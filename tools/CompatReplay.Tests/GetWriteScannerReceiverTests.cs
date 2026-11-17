using System.Text.RegularExpressions;
using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

/// <summary>
/// The scan ignores in-memory names (Add, Append, AddDays, Consume ...) only when the receiver is clearly not a store.
/// A name called on a receiver that looks like a repository, store, collection, db, context, cache, ledger or publisher,
/// or called bare (no receiver), counts as a write.
/// </summary>
public sealed class GetWriteScannerReceiverTests
{
    [Theory]
    [InlineData("list.Add(x);")]
    [InlineData("items.AddRange(more);")]
    [InlineData("sb.Append(\"a\").AppendLine();")]
    [InlineData("var d = now.AddDays(1);")]
    [InlineData("_parser.Consume(line);")]
    [InlineData("names.Remove(x);")]
    public void An_in_memory_name_on_a_plain_receiver_is_ignored(string body) =>
        GetWriteScanner.FlaggedCalls(body).Should().BeEmpty();

    [Theory]
    [InlineData("_repository.Add(x);", "Add")]
    [InlineData("_userRepo.AddRange(x);", "AddRange")]
    [InlineData("_store.Append(x);", "Append")]
    [InlineData("_fileStore.AppendLine(x);", "AppendLine")]
    [InlineData("_db.Items.Add(x);", "Add")]
    [InlineData("database.Add(x);", "Add")]
    [InlineData("_dbContext.Set.Add(x);", "Add")]
    [InlineData("_auditLedger.Append(x);", "Append")]
    [InlineData("_publisher.Consume(x);", "Consume")]
    [InlineData("_Cache.Remove(k);", "Remove")]
    [InlineData("_collection.EnsureIndexes();", "EnsureIndexes")]
    [InlineData("db.GetCollection<T>(\"x\").Add(y);", "Add")]
    [InlineData("_repo?.Add(x);", "Add")]
    public void An_ignored_name_on_a_store_like_receiver_is_flagged(string body, string name) =>
        GetWriteScanner.FlaggedCalls(body).Should().Contain(name);

    [Theory]
    [InlineData("Add(x);")]
    [InlineData("AddRange(x);")]
    [InlineData("this.Add(x);")]
    [InlineData("base.Append(x);")]
    [InlineData("var t = await MarkLiveAsync(f);")]
    public void A_bare_call_is_a_write(string body) =>
        GetWriteScanner.FlaggedCalls(body).Should().NotBeEmpty();

    [Theory]
    [InlineData("return SetErrorMessage(\"x\");")]
    [InlineData("var k = StoreKey(a, b);")]
    [InlineData("CreateErrorResponse(404);")]
    public void A_bare_call_to_a_project_helper_with_a_distinctive_name_is_not_a_write(string body) =>
        GetWriteScanner.FlaggedCalls(body).Should().BeEmpty();

    [Theory]
    [InlineData("_repository.SetErrorMessage(\"x\");")]
    [InlineData("_store.StoreKey(a);")]
    [InlineData("_db.CreateErrorResponse(1);")]
    public void A_distinctive_helper_name_on_a_store_like_receiver_is_still_flagged(string body) =>
        GetWriteScanner.FlaggedCalls(body).Should().NotBeEmpty();

    [Theory]
    [InlineData("_repo.EnsureIndexes();")]
    [InlineData("await repo.EnsureIndexesAsync();")]
    [InlineData("x.EnsureIndexesAsync(ct);")]
    [InlineData("x.MarkLiveAsync(f);")]
    public void EnsureIndexes_and_MarkLiveAsync_are_never_ignored(string body) =>
        GetWriteScanner.FlaggedCalls(body).Should().NotBeEmpty();

    [Fact]
    public void No_ignored_name_is_ignored_on_a_store_like_or_missing_receiver_anywhere_in_the_sources()
    {
        var root = CorpusBuilderTests.RepoRoot();
        var offenders = new List<string>();
        var seen = 0;
        foreach (var scope in new[] { Path.Combine(root, "import"), Path.Combine(root, "server", "src") })
        {
            foreach (var file in Directory.EnumerateFiles(scope, "*.cs", SearchOption.AllDirectories)
                         .Where(f => !f.Contains("/bin/") && !f.Contains("/obj/") && !f.Contains("/tests/", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var call in GetWriteScanner.CallsOf(File.ReadAllText(file)))
                {
                    if (!GetWriteScanner.IsIgnoredName(call.Name))
                    {
                        continue;
                    }

                    seen++;
                    var storeLike = call.Receiver is null ? !GetWriteScanner.IsHelperName(call.Name) : GetWriteScanner.StoreReceiver.IsMatch(call.Receiver);
                    if (storeLike && GetWriteScanner.IsIgnored(call))
                    {
                        offenders.Add($"{Path.GetRelativePath(root, file)}: {call.Receiver}.{call.Name}");
                    }
                }
            }
        }

        seen.Should().BeGreaterThan(100, "the sweep must actually see the ignored names");
        offenders.Should().BeEmpty();
    }

    [Fact]
    public void The_store_receiver_pattern_is_the_agreed_one() =>
        GetWriteScanner.StoreReceiver.ToString().Should().Be("repo|store|collection|db|database|context|cache|ledger|publisher");

    [Fact]
    public void The_receiver_pattern_ignores_case() =>
        GetWriteScanner.StoreReceiver.Options.HasFlag(RegexOptions.IgnoreCase).Should().BeTrue();
}
