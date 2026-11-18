using System.Net.Http.Headers;

namespace CompatReplay;

/// <summary>
/// Run settings. <c>OldBases</c> and <c>NewBases</c> map an area (or "gateway", or "*" for all) to a base URL.
/// Reads carry <c>TenantKey</c>; writes carry <c>WriteTenantKey</c>, the compatibility tenant's own key.
/// </summary>
public sealed record ReplayOptions(
    IReadOnlyDictionary<string, Uri> OldBases,
    IReadOnlyDictionary<string, Uri> NewBases,
    string? TenantKey,
    string? WriteTenantKey,
    string? BearerToken,
    string? WriteBearerToken,
    bool IncludeMutating,
    string? CompatTenantId,
    IReadOnlyCollection<string>? Areas,
    NormaliseRules Rules,
    AcceptedDifferences Accepted)
{
    internal Uri? BaseFor(IReadOnlyDictionary<string, Uri> bases, ReplayRequest request)
    {
        var key = request.Tags?.Contains("entry:gateway", StringComparer.OrdinalIgnoreCase) == true ? "gateway" : request.Area;
        return bases.TryGetValue(key, out var found) ? found : bases.GetValueOrDefault("*");
    }
}

public sealed record AcceptedHit(Difference Difference, string Id);

public sealed record ItemOutcome(ReplayRequest Request, IReadOnlyList<Difference> Unexpected, IReadOnlyList<AcceptedHit> Accepted);

public sealed record ReplayRun(
    ReplayOptions Options,
    int CorpusSize,
    IReadOnlyList<ItemOutcome> Outcomes,
    int SkippedMutating,
    int SkippedManual,
    int SkippedNoBase = 0,
    int SkippedArea = 0)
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
        var skippedNoBase = 0;
        var skippedArea = 0;
        foreach (var request in corpus)
        {
            if (options.Areas is { Count: > 0 } && !options.Areas.Contains(request.Area, StringComparer.OrdinalIgnoreCase))
            {
                skippedArea++;
                continue;
            }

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

            if (options.BaseFor(options.OldBases, request) is null || options.BaseFor(options.NewBases, request) is null)
            {
                skippedNoBase++;
                continue;
            }

            outcomes.Add(await RunOneAsync(request, client, options, cancellationToken).ConfigureAwait(false));
        }

        return new ReplayRun(options, corpus.Count, outcomes, skippedMutating, skippedManual, skippedNoBase, skippedArea);
    }

    private static async Task<ItemOutcome> RunOneAsync(ReplayRequest request, HttpClient client, ReplayOptions options, CancellationToken cancellationToken)
    {
        var oldBase = options.BaseFor(options.OldBases, request)!;
        var newBase = options.BaseFor(options.NewBases, request)!;
        var oldOk = StaysOnHost(oldBase, request.OldUrl);
        var newOk = StaysOnHost(newBase, request.NewUrl);
        if (!oldOk || !newOk)
        {
            // If either URL is refused, send neither: half a pair would still reach a service.
            var refused = new List<Difference>();
            if (!oldOk)
            {
                refused.Add(new Difference(DifferenceKind.Transport, "old", "RefusedHost"));
            }

            if (!newOk)
            {
                refused.Add(new Difference(DifferenceKind.Transport, "new", "RefusedHost"));
            }

            return new ItemOutcome(request, refused, []);
        }

        using var oldResult = await SendAsync(request, oldBase, request.OldUrl, client, options, cancellationToken).ConfigureAwait(false);
        using var newResult = await SendAsync(request, options.BaseFor(options.NewBases, request)!, request.NewUrl, client, options, cancellationToken).ConfigureAwait(false);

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

    /// <summary>The text is checked before it is parsed against the base: Uri drops tabs and newlines, so "/\t/evil.test/x" would become "//evil.test/x".</summary>
    private static bool StaysOnHost(Uri baseUri, string url)
    {
        if (!Corpus.IsRelativePath(url))
        {
            return false;
        }

        try
        {
            return SameOrigin(new Uri(baseUri, url), baseUri);
        }
        catch (UriFormatException)
        {
            return false;
        }
    }

    private static bool SameOrigin(Uri target, Uri baseUri) =>
        target.Scheme == baseUri.Scheme && target.Host.Equals(baseUri.Host, StringComparison.OrdinalIgnoreCase) && target.Port == baseUri.Port;

    private sealed record Sent(HttpResponseMessage? Response, string? Error) : IDisposable
    {
        public void Dispose() => Response?.Dispose();
    }

    private static async Task<Sent> SendAsync(ReplayRequest request, Uri baseUri, string url, HttpClient client, ReplayOptions options, CancellationToken cancellationToken)
    {
        // A corpus URL must stay on the configured base host: never send anything elsewhere.
        if (!StaysOnHost(baseUri, url))
        {
            return new Sent(null, "RefusedHost");
        }

        var target = new Uri(baseUri, url);

        if (request.Mutates && request.Tags?.Contains("no-tenant-key", StringComparer.OrdinalIgnoreCase) == true)
        {
            return new Sent(null, "RefusedWriteWithoutTenantKey");
        }

        using var message = new HttpRequestMessage(new HttpMethod(request.Method), target);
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

        var anonymous = request.Tags?.Contains("anonymous", StringComparer.OrdinalIgnoreCase) == true
            || request.Tags?.Contains("no-bearer", StringComparer.OrdinalIgnoreCase) == true;
        var hostTenant = request.Tags?.Contains("no-tenant-key", StringComparer.OrdinalIgnoreCase) == true;
        var key = request.Mutates ? options.WriteTenantKey : options.TenantKey;
        var bearer = request.Mutates ? options.WriteBearerToken ?? options.BearerToken : options.BearerToken;
        if (key is not null && !hostTenant)
        {
            message.Headers.Remove("x-blocks-key");
            message.Headers.TryAddWithoutValidation("x-blocks-key", key);
        }

        // Anonymous and no-bearer (cookie-only) rows are sent without a bearer; the tenant key only names the tenant.
        if (bearer is not null && !anonymous)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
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
