using System.Net.Http.Headers;

namespace CompatReplay;

public sealed record ReplayOptions(
    Uri OldBase,
    Uri NewBase,
    string? TenantKey,
    string? BearerToken,
    bool IncludeMutating,
    NormaliseRules Rules,
    AcceptedDifferences Accepted);

public sealed record AcceptedHit(Difference Difference, string Id);

public sealed record ItemOutcome(ReplayRequest Request, IReadOnlyList<Difference> Unexpected, IReadOnlyList<AcceptedHit> Accepted);

public sealed record ReplayRun(
    ReplayOptions Options,
    int CorpusSize,
    IReadOnlyList<ItemOutcome> Outcomes,
    int SkippedMutating,
    int SkippedManual)
{
    public int UnexpectedCount => Outcomes.Sum(o => o.Unexpected.Count);

    public int AcceptedCount => Outcomes.Sum(o => o.Accepted.Count);

    public int EqualCount => Outcomes.Count(o => o.Unexpected.Count == 0 && o.Accepted.Count == 0);
}

public static class Replayer
{
    /// <summary>Sends each corpus request to the old and the new service and sorts the differences into accepted and unexpected.</summary>
    public static async Task<ReplayRun> RunAsync(IReadOnlyList<ReplayRequest> corpus, HttpClient client, ReplayOptions options, CancellationToken cancellationToken = default)
    {
        var outcomes = new List<ItemOutcome>();
        var skippedMutating = 0;
        var skippedManual = 0;
        foreach (var request in corpus)
        {
            if (request.Tags?.Contains("manual", StringComparer.OrdinalIgnoreCase) == true)
            {
                skippedManual++;
                continue;
            }

            if (request.Mutates && !options.IncludeMutating)
            {
                skippedMutating++;
                continue;
            }

            outcomes.Add(await RunOneAsync(request, client, options, cancellationToken).ConfigureAwait(false));
        }

        return new ReplayRun(options, corpus.Count, outcomes, skippedMutating, skippedManual);
    }

    private static async Task<ItemOutcome> RunOneAsync(ReplayRequest request, HttpClient client, ReplayOptions options, CancellationToken cancellationToken)
    {
        using var oldResult = await SendAsync(request, options.OldBase, request.OldUrl, client, options, cancellationToken).ConfigureAwait(false);
        using var newResult = await SendAsync(request, options.NewBase, request.NewUrl, client, options, cancellationToken).ConfigureAwait(false);

        var transport = new List<Difference>();
        if (oldResult.Error is not null)
        {
            transport.Add(new Difference(DifferenceKind.Transport, "old", oldResult.Error));
        }

        if (newResult.Error is not null)
        {
            transport.Add(new Difference(DifferenceKind.Transport, "new", newResult.Error));
        }

        if (transport.Count > 0)
        {
            return new ItemOutcome(request, transport, []);
        }

        var result = Comparer.Compare(oldResult.Response!, newResult.Response!, options.Rules);
        var unexpected = new List<Difference>();
        var accepted = new List<AcceptedHit>();
        foreach (var difference in result.Differences)
        {
            if (options.Accepted.Find(request, result, difference) is { } entry)
            {
                accepted.Add(new AcceptedHit(difference, entry.Id));
            }
            else
            {
                unexpected.Add(difference);
            }
        }

        return new ItemOutcome(request, unexpected, accepted);
    }

    private sealed record Sent(HttpResponseMessage? Response, string? Error) : IDisposable
    {
        public void Dispose() => Response?.Dispose();
    }

    private static async Task<Sent> SendAsync(ReplayRequest request, Uri baseUri, string url, HttpClient client, ReplayOptions options, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri(baseUri, url));
        if (request.Body is not null)
        {
            message.Content = new ByteArrayContent(request.Body);
        }

        foreach (var (name, value) in request.Headers)
        {
            if (!message.Headers.TryAddWithoutValidation(name, value))
            {
                message.Content ??= new ByteArrayContent([]);
                message.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        if (options.TenantKey is not null)
        {
            message.Headers.Remove("x-blocks-key");
            message.Headers.TryAddWithoutValidation("x-blocks-key", options.TenantKey);
        }

        if (options.BearerToken is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.BearerToken);
        }

        try
        {
            // The body is read into memory so the comparer can look at it after the request message is gone.
            var response = await client.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            response.RequestMessage = new HttpRequestMessage(message.Method, message.RequestUri);
            return new Sent(response, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // The type only: messages can echo URLs or credentials.
            return new Sent(null, e.GetType().Name);
        }
    }
}
