using Blocks.DataTransfer.Contracts;
using Blocks.Secrets;
using Microsoft.Extensions.Logging;

namespace Blocks.DataTransfer.Internal;

/// <summary>
/// Which names exist in the caller's tenant secrets, by exact name across every result page (adapted from
/// ProxyVariableResolver and ProxySecretIdBinder, never called). A lookup failure is <c>Unavailable</c>, never an error.
/// </summary>
internal static partial class SecretNameLookup
{
    private const int _pageSize = 50;
    private const int _maxPages = 100;

    public static async Task<SecretNameCheck> CheckAsync(
        ISecretService secrets, IReadOnlyCollection<string> names, ILogger logger, CancellationToken ct)
    {
        var distinct = (names ?? []).Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count == 0) return new SecretNameCheck();

        try
        {
            var missing = new List<string>();
            var duplicates = new List<string>();
            foreach (var name in distinct)
            {
                var matches = await CountExactAsync(secrets, name, ct).ConfigureAwait(false);
                if (matches == 0) missing.Add(name);
                else if (matches > 1) duplicates.Add(name);
            }

            return new SecretNameCheck { Missing = missing, Duplicates = duplicates };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogUnavailable(logger, ex.GetType().Name);
            return new SecretNameCheck { Unavailable = true };
        }
    }

    private static async Task<int> CountExactAsync(ISecretService secrets, string name, CancellationToken ct)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 1; page <= _maxPages; page++)
        {
            var found = await secrets.FindAsync(new SecretFilter { Search = name, PageSize = _pageSize, PageNumber = page }, ct)
                .ConfigureAwait(false);
            var data = found?.Data ?? [];
            foreach (var secret in data)
            {
                if (string.Equals(secret.Name, name, StringComparison.Ordinal) && !string.IsNullOrEmpty(secret.SecretId))
                {
                    ids.Add(secret.SecretId);
                }
            }

            if (data.Count < _pageSize || (long)page * _pageSize >= (found?.TotalCount ?? 0)) break;
        }

        return ids.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer secret check: the secret store could not be read ({ExceptionType}); secrets are reported as unavailable.")]
    private static partial void LogUnavailable(ILogger logger, string exceptionType);
}
