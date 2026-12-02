using System.Globalization;
using System.Text.Json;
using MongoDB.Bson;
using Workflow.DomainService.Utils;

namespace Functions.DomainService.Nodes
{
    /// <summary>What came back from one function call: status, the safe headers and the body text.</summary>
    public sealed record FunctionCallAnswer(int Status, IReadOnlyDictionary<string, string> Headers, string Body);

    /// <summary>
    /// Turns a function's answer into the step's output <c>{ status, headers, body }</c> (body = parsed JSON or text), or,
    /// for a non-2xx answer, into a plain error message built from the function's error body <c>{ code, message, fix }</c>.
    /// </summary>
    public static class FunctionCallResponse
    {
        public const int MaxShownTextChars = 500;
        public const string TimeoutCode = "FN_TIMEOUT";

        /// <summary>Headers copied to the output; everything else (cookies, internal headers) is left out.</summary>
        public static readonly IReadOnlySet<string> SafeHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "content-type", "content-length", "content-language", "cache-control", "etag", "last-modified", "location",
            "retry-after", "x-request-id",
        };

        public static string NeedsSignedInCaller(int status) =>
            "This function needs a signed-in caller. This workflow ran without one, so the call was refused "
            + $"({status.ToString(CultureInfo.InvariantCulture)}). Make the function public, or start the workflow as a signed-in user.";

        public const string MissingAccess =
            "The user who started this workflow is missing a role or permission this function needs (403). "
            + "Give the user that role or permission, or change who can call the function.";

        public static string Timeout(int seconds) =>
            $"The function did not answer within {seconds.ToString(CultureInfo.InvariantCulture)} s. "
            + "For longer work, start it in the function with ctx.queue.add(...) and answer at once.";

        public static bool IsSuccess(int status) => status is >= 200 and < 300;

        /// <summary>The output of a 2xx answer.</summary>
        public static BsonDocument Output(FunctionCallAnswer answer)
        {
            ArgumentNullException.ThrowIfNull(answer);
            var headers = new BsonDocument();
            foreach (var (name, value) in answer.Headers.Where(h => SafeHeaders.Contains(h.Key)).OrderBy(h => h.Key, StringComparer.Ordinal))
                headers[name.ToLowerInvariant()] = value;
            return new BsonDocument
            {
                { "status", answer.Status },
                { "headers", headers },
                { "body", BodyOf(answer.Body) },
            };
        }

        /// <summary>The plain error message of a non-2xx answer. <paramref name="sentToken"/>: a user token went with the call.</summary>
        public static string ErrorMessage(FunctionCallAnswer answer, bool sentToken, int timeoutSeconds)
        {
            ArgumentNullException.ThrowIfNull(answer);
            var error = ErrorBody.Parse(answer.Body);
            if (answer.Status == 504 && error.Code == TimeoutCode) return Timeout(timeoutSeconds);
            if (!sentToken && answer.Status is 401 or 403) return NeedsSignedInCaller(answer.Status);

            var detail = error.Describe() ?? Shorten(answer.Body);
            var head = sentToken && answer.Status == 403
                ? MissingAccess
                : $"The function answered {answer.Status.ToString(CultureInfo.InvariantCulture)}.";
            return string.IsNullOrEmpty(detail) ? head : $"{head} {detail}";
        }

        private static BsonValue BodyOf(string body)
        {
            if (string.IsNullOrEmpty(body)) return BsonNull.Value;
            try
            {
                using var json = JsonDocument.Parse(body);
                return BsonJsonConverter.ToBsonValue(json.RootElement.Clone());
            }
            catch (JsonException)
            {
                return new BsonString(body);
            }
        }

        private static string Shorten(string text)
        {
            var trimmed = (text ?? string.Empty).Trim();
            return trimmed.Length <= MaxShownTextChars ? trimmed : trimmed[..MaxShownTextChars] + "…";
        }

        /// <summary>The function's error body <c>{ code, message, fix }</c>; parts that are missing stay null.</summary>
        private sealed record ErrorBody(string? Code, string? Message, string? Fix)
        {
            private static readonly ErrorBody None = new(null, null, null);

            public static ErrorBody Parse(string body)
            {
                if (string.IsNullOrWhiteSpace(body)) return None;
                try
                {
                    using var json = JsonDocument.Parse(body);
                    var root = json.RootElement;
                    return root.ValueKind == JsonValueKind.Object ? new ErrorBody(Text(root, "code"), Text(root, "message"), Text(root, "fix")) : None;
                }
                catch (JsonException)
                {
                    return None;
                }
            }

            /// <summary>"message (CODE). Fix: fix" with the parts that exist, or null when there is no message.</summary>
            public string? Describe()
            {
                if (string.IsNullOrWhiteSpace(Message)) return null;
                var text = Shorten(Message);
                if (!string.IsNullOrWhiteSpace(Code)) text += $" ({Code})";
                if (!string.IsNullOrWhiteSpace(Fix)) text += $". Fix: {Shorten(Fix)}";
                return text;
            }

            private static string? Text(JsonElement root, string name)
                => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
    }
}
