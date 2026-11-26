using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json.Linq;
using Workflow.DomainService.Services;

namespace Workflow.DomainService.Nodes.ActionHttpRequestV1
{
    /// <summary>
    /// A body that cannot be sent, found before anything is sent. <see cref="Code"/> is the stable error code
    /// written to the request log; the message is shown in the execution log and never carries body text,
    /// base64, file content or a URL.
    /// </summary>
    public sealed class HttpRequestBodyException : Exception
    {
        public HttpRequestBodyException() : this(string.Empty, string.Empty) { }

        public HttpRequestBodyException(string message) : this(string.Empty, message) { }

        public HttpRequestBodyException(string message, Exception innerException) : this(string.Empty, message, innerException) { }

        public HttpRequestBodyException(string code, string message, Exception? inner = null) : base(message, inner)
        {
            Code = code;
        }

        public string Code { get; }

        /// <summary>The message with the 1-based item number appended, as for an invalid JSON body.</summary>
        public string ForItem(int index) => $"{Message} (item {index + 1})";

        internal static HttpRequestBodyException EmptyForm() =>
            new("EmptyFormBody", "Form URL-encoded body has no fields.");

        internal static HttpRequestBodyException EmptyMultipart() =>
            new("EmptyMultipartBody", "Multipart body has no parts.");

        internal static HttpRequestBodyException EmptyBinary() =>
            new("EmptyBinaryBody", "Binary body is empty: set a file ID or base64 data.");

        internal static HttpRequestBodyException BlankFieldName(int row) =>
            new("BlankFieldName", $"A body field has no name (row {row}).");

        internal static HttpRequestBodyException BlankFileId(string key) =>
            new("BlankFileId", $"Multipart part '{key}' has no file ID.");

        internal static HttpRequestBodyException InvalidBase64() =>
            new("InvalidBase64", "Binary body is not valid base64.");

        internal static HttpRequestBodyException MultipleBinaryFiles(int count) =>
            new("MultipleBinaryFiles", $"Binary body takes one file; {count} were given.");

        internal static HttpRequestBodyException ShapeMismatch(HttpBodyContentType type) =>
            new("BodyShapeMismatch",
                $"Body does not match the body type '{HttpBodyContentTypeConverter.ToName(type)}': expected {ExpectedShape(type)}.");

        private static string ExpectedShape(HttpBodyContentType type) => type switch
        {
            HttpBodyContentType.FormUrlEncoded => "an object of fields",
            HttpBodyContentType.Multipart => "a list of parts",
            _ => "text",
        };
    }

    /// <summary>One multipart row after filling: a text part, or one or more Storage files under one name.</summary>
    public sealed record HttpBodyPart(string Name, string? Text, IReadOnlyList<string> FileIds)
    {
        public bool IsFile => Text is null;
    }

    /// <summary>
    /// A body after its values are filled in and its shape is checked, before any file is read. Only
    /// <see cref="HttpBodyContentType.Multipart"/> and <see cref="HttpBodyContentType.Binary"/> name files.
    /// </summary>
    public sealed class HttpBodyPlan
    {
        public HttpBodyContentType Type { get; init; }

        /// <summary>Filled text for JSON, text, XML and HTML; empty means no body, as before.</summary>
        public string Text { get; init; } = string.Empty;

        public IReadOnlyList<KeyValuePair<string, string>> FormFields { get; init; } = [];

        public IReadOnlyList<HttpBodyPart> Parts { get; init; } = [];

        /// <summary>The binary body's file id.</summary>
        public string? FileId { get; init; }

        /// <summary>The binary base64 body without its data URI prefix, and its media type when the prefix gave one.</summary>
        public string? Base64 { get; init; }

        public string? Base64MediaType { get; init; }

        public int Base64DecodedLength { get; init; }

        /// <summary>Every file the body reads, in send order.</summary>
        public IReadOnlyList<WorkflowFileRequest> Files => Type switch
        {
            HttpBodyContentType.Multipart => Parts
                .Where(p => p.IsFile)
                .SelectMany(p => p.FileIds.Select(id => new WorkflowFileRequest(id, p.Name)))
                .ToList(),
            HttpBodyContentType.Binary when FileId is not null => [new WorkflowFileRequest(FileId, "body")],
            _ => [],
        };
    }

    /// <summary>
    /// Builds the HTTP Request step's body for each <see cref="HttpBodyContentType"/> in two steps:
    /// <see cref="Plan"/> fills and checks it without I/O, then <see cref="BuildAsync"/> reads files (streamed to
    /// temp files) and decodes base64 (into a temp file) and returns the <see cref="HttpContent"/>. Files are
    /// sent with <see cref="StreamContent"/>, so a file is never held in memory.
    /// </summary>
    public sealed class HttpRequestBodyBuilder
    {
        private const string _contentTypeHeader = "Content-Type";
        private const string _octetStream = "application/octet-stream";
        private const string _dataUriPrefix = "data:";
        private const string _base64Marker = ";base64";

        // Content headers belong on the content; HttpRequestHeaders.Add throws for them.
        private static readonly HashSet<string> _contentHeaderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Allow", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Length",
            "Content-Location", "Content-MD5", "Content-Range", _contentTypeHeader, "Expires", "Last-Modified",
        };

        private readonly IWorkflowFileResolver _files;

        public HttpRequestBodyBuilder(IWorkflowFileResolver files)
        {
            _files = files;
        }

        /// <summary>Whether a header is a content header, which goes on the body rather than the request.</summary>
        public static bool IsContentHeader(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            return _contentHeaderNames.Contains(name.Trim());
        }

        /// <summary>
        /// Fills <paramref name="body"/> for <paramref name="type"/> and checks it (E2–E6, E8, E11–E13).
        /// <paramref name="fillText"/> fills <c>{{…}}</c> values as plain text; <paramref name="fillJson"/>
        /// fills them JSON-safe and throws for a body that is not valid JSON afterwards (E1).
        /// </summary>
        public HttpBodyPlan Plan(
            HttpBodyContentType type, JToken? body, Func<string, string> fillText, Func<string, string> fillJson)
        {
            ArgumentNullException.ThrowIfNull(fillText);
            ArgumentNullException.ThrowIfNull(fillJson);
            var plan = type switch
            {
                HttpBodyContentType.FormUrlEncoded => PlanForm(body, fillText),
                HttpBodyContentType.Multipart => PlanMultipart(body, fillText),
                HttpBodyContentType.Binary => PlanBinaryFile(body, fillText),
                HttpBodyContentType.BinaryBase64 => PlanBase64(body, fillText),
                _ => PlanText(type, body, fillText, fillJson),
            };

            // Limits apply only to bodies that carry files or bytes; text bodies never touch the resolver (C11).
            var fileCount = plan.Files.Count;
            if (fileCount > 0 && fileCount > _files.Options.MaxFileCount)
                throw Wrap(WorkflowFileException.TooMany(fileCount, _files.Options.MaxFileCount));
            if (plan.Base64DecodedLength > 0 && plan.Base64DecodedLength > _files.Options.MaxTotalBytes)
                throw Wrap(WorkflowFileException.TooLarge(_files.Options.MaxTotalBytes));
            return plan;
        }

        /// <summary>
        /// Reads the plan's files and decodes its base64, then returns the content with its headers, or null for
        /// no body. A manual <c>Content-Type</c> in <paramref name="contentHeaders"/> replaces the computed one,
        /// except for multipart, whose boundary must stay. Temp files go into <paramref name="tempFiles"/>; the
        /// caller disposes it once the request finishes. Throws <see cref="HttpRequestBodyException"/> (E7–E10).
        /// </summary>
        public async Task<HttpContent?> BuildAsync(
            HttpBodyPlan plan,
            IReadOnlyDictionary<string, string> contentHeaders,
            WorkflowFileScope scope,
            WorkflowTempFiles tempFiles,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(contentHeaders);
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(tempFiles);
            HttpContent? content;
            try
            {
                content = plan.Type switch
                {
                    HttpBodyContentType.FormUrlEncoded => new FormUrlEncodedContent(plan.FormFields),
                    HttpBodyContentType.Multipart => await BuildMultipartAsync(plan, scope, tempFiles, ct).ConfigureAwait(false),
                    HttpBodyContentType.Binary => await BuildBinaryFileAsync(plan, scope, tempFiles, ct).ConfigureAwait(false),
                    HttpBodyContentType.BinaryBase64 => await BuildBase64Async(plan, tempFiles, ct).ConfigureAwait(false),
                    _ => plan.Text.Length == 0 ? null : new StringContent(plan.Text, Encoding.UTF8, TextMediaType(plan.Type)),
                };
            }
            catch (WorkflowFileException ex)
            {
                throw Wrap(ex);
            }

            if (content is not null)
                ApplyContentHeaders(content, contentHeaders, plan.Type);
            return content;
        }

        private static HttpRequestBodyException Wrap(WorkflowFileException ex) => new(ex.Code, ex.Message, ex);

        private static string TextMediaType(HttpBodyContentType type) => type switch
        {
            HttpBodyContentType.Text => "text/plain",
            HttpBodyContentType.Xml => "application/xml",
            HttpBodyContentType.Html => "text/html",
            _ => "application/json",
        };

        private static void ApplyContentHeaders(
            HttpContent content, IReadOnlyDictionary<string, string> headers, HttpBodyContentType type)
        {
            foreach (var (name, value) in headers)
            {
                // The length is the content's own; a second value would make the request invalid.
                if (string.Equals(name.Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(name.Trim(), _contentTypeHeader, StringComparison.OrdinalIgnoreCase))
                {
                    // Multipart keeps its generated boundary (C8).
                    if (type == HttpBodyContentType.Multipart) continue;
                    content.Headers.Remove(_contentTypeHeader);
                }
                content.Headers.TryAddWithoutValidation(name.Trim(), value);
            }
        }

        // ----- Plan ------------------------------------------------------------------------------------------

        private static HttpBodyPlan PlanText(
            HttpBodyContentType type, JToken? body, Func<string, string> fillText, Func<string, string> fillJson)
        {
            var text = TextOf(body, type).Trim();
            string filled;
            if (text.Length == 0)
                filled = string.Empty;
            else if (type == HttpBodyContentType.Json)
                filled = fillJson(text);
            else
                filled = fillText(text);
            return new HttpBodyPlan { Type = type, Text = filled };
        }

        private static HttpBodyPlan PlanForm(JToken? body, Func<string, string> fillText)
        {
            if (body is not JObject fields)
                throw HttpRequestBodyException.ShapeMismatch(HttpBodyContentType.FormUrlEncoded);
            if (!fields.HasValues)
                throw HttpRequestBodyException.EmptyForm();

            var pairs = new List<KeyValuePair<string, string>>();
            var row = 0;
            foreach (var property in fields.Properties())
            {
                row++;
                var name = fillText(property.Name).Trim();
                if (name.Length == 0)
                    throw HttpRequestBodyException.BlankFieldName(row);
                pairs.Add(new(name, fillText(ScalarText(property.Value))));
            }
            return new HttpBodyPlan { Type = HttpBodyContentType.FormUrlEncoded, FormFields = pairs };
        }

        private static HttpBodyPlan PlanMultipart(JToken? body, Func<string, string> fillText)
        {
            if (body is not JArray rows || rows.Any(r => r is not JObject))
                throw HttpRequestBodyException.ShapeMismatch(HttpBodyContentType.Multipart);
            if (rows.Count == 0)
                throw HttpRequestBodyException.EmptyMultipart();

            var parts = new List<HttpBodyPart>(rows.Count);
            var row = 0;
            foreach (var part in rows.Cast<JObject>())
            {
                row++;
                var name = fillText(ScalarText(part["key"])).Trim();
                if (name.Length == 0)
                    throw HttpRequestBodyException.BlankFieldName(row);

                // Any type other than "file" is a text part.
                var isFile = string.Equals(ScalarText(part["type"]).Trim(), "file", StringComparison.OrdinalIgnoreCase);
                if (!isFile)
                {
                    parts.Add(new HttpBodyPart(name, fillText(ScalarText(part["value"])), []));
                    continue;
                }

                var ids = FileIds(part["value"], fillText);
                if (ids.Count == 0)
                    throw HttpRequestBodyException.BlankFileId(name);
                parts.Add(new HttpBodyPart(name, null, ids));
            }
            return new HttpBodyPlan { Type = HttpBodyContentType.Multipart, Parts = parts };
        }

        private static HttpBodyPlan PlanBinaryFile(JToken? body, Func<string, string> fillText)
        {
            var text = TextOf(body, HttpBodyContentType.Binary);
            if (text.Trim().Length == 0)
                throw HttpRequestBodyException.EmptyBinary();

            var ids = FileIds(new JValue(text), fillText);
            return ids.Count switch
            {
                0 => throw HttpRequestBodyException.EmptyBinary(),
                1 => new HttpBodyPlan { Type = HttpBodyContentType.Binary, FileId = ids[0] },
                _ => throw HttpRequestBodyException.MultipleBinaryFiles(ids.Count),
            };
        }

        private static HttpBodyPlan PlanBase64(JToken? body, Func<string, string> fillText)
        {
            var text = TextOf(body, HttpBodyContentType.BinaryBase64);
            var filled = text.Trim().Length == 0 ? string.Empty : fillText(text).Trim();
            if (filled.Length == 0)
                throw HttpRequestBodyException.EmptyBinary();

            string? mediaType = null;
            var data = filled;
            if (filled.StartsWith(_dataUriPrefix, StringComparison.OrdinalIgnoreCase))
                (mediaType, data) = SplitDataUri(filled);

            if (data.Trim().Length == 0 || !Base64.IsValid(data.AsSpan(), out var decodedLength))
                throw HttpRequestBodyException.InvalidBase64();

            return new HttpBodyPlan
            {
                Type = HttpBodyContentType.BinaryBase64,
                Base64 = data,
                Base64MediaType = mediaType,
                Base64DecodedLength = decodedLength,
            };
        }

        /// <summary>
        /// Splits <c>data:[&lt;type&gt;][;param…];base64,&lt;data&gt;</c>. A data URI that is not base64, or
        /// whose media type does not parse, is invalid. A missing type means none (octet-stream).
        /// </summary>
        private static (string? MediaType, string Data) SplitDataUri(string uri)
        {
            var comma = uri.IndexOf(',', StringComparison.Ordinal);
            if (comma < 0)
                throw HttpRequestBodyException.InvalidBase64();

            var meta = uri[_dataUriPrefix.Length..comma].Trim();
            if (!meta.EndsWith(_base64Marker, StringComparison.OrdinalIgnoreCase))
                throw HttpRequestBodyException.InvalidBase64();

            var mediaType = meta[..^_base64Marker.Length].Trim();
            if (mediaType.Length == 0)
                return (null, uri[(comma + 1)..]);
            if (!MediaTypeHeaderValue.TryParse(mediaType, out _))
                throw HttpRequestBodyException.InvalidBase64();
            return (mediaType, uri[(comma + 1)..]);
        }

        /// <summary>
        /// The file ids a File value names. A JSON array of strings (as a value, or as text after filling) is a
        /// list; any other text is one id, trimmed. Blank ids are dropped.
        /// </summary>
        private static List<string> FileIds(JToken? value, Func<string, string> fillText)
        {
            if (value is JArray array)
                return array.Select(item => fillText(ScalarText(item)).Trim()).Where(id => id.Length > 0).ToList();

            var filled = fillText(ScalarText(value)).Trim();
            if (filled.StartsWith('[') && TryReadStringArray(filled, out var ids))
                return ids.Select(id => id.Trim()).Where(id => id.Length > 0).ToList();
            return filled.Length == 0 ? [] : [filled];
        }

        private static bool TryReadStringArray(string text, out List<string> values)
        {
            values = [];
            try
            {
                if (JToken.Parse(text) is not JArray array || array.Any(item => item.Type != JTokenType.String))
                    return false;
                values = array.Select(item => item.Value<string>() ?? string.Empty).ToList();
                return true;
            }
            catch (Newtonsoft.Json.JsonReaderException)
            {
                return false;
            }
        }

        /// <summary>A text body: a string (or a missing/null body, read as empty). Anything else does not match the type.</summary>
        private static string TextOf(JToken? body, HttpBodyContentType type) => body?.Type switch
        {
            null or JTokenType.Null or JTokenType.Undefined => string.Empty,
            JTokenType.String => body.Value<string>() ?? string.Empty,
            _ => throw HttpRequestBodyException.ShapeMismatch(type),
        };

        /// <summary>A row's key, type or value as text: a string as is, null as empty, anything else as its JSON text.</summary>
        private static string ScalarText(JToken? token) => token?.Type switch
        {
            null or JTokenType.Null or JTokenType.Undefined => string.Empty,
            JTokenType.String => token.Value<string>() ?? string.Empty,
            _ => token.ToString(Newtonsoft.Json.Formatting.None),
        };

        // ----- Build -----------------------------------------------------------------------------------------

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
            Justification = "Each part is added to the multipart content, which owns and disposes it with the request.")]
        private async Task<HttpContent> BuildMultipartAsync(
            HttpBodyPlan plan, WorkflowFileScope scope, WorkflowTempFiles tempFiles, CancellationToken ct)
        {
            var files = await _files.ResolveAsync(plan.Files, scope, tempFiles, ct).ConfigureAwait(false);
            var next = 0;
            var content = new MultipartFormDataContent();
            try
            {
                foreach (var part in plan.Parts)
                {
                    if (!part.IsFile)
                    {
                        content.Add(new StringContent(part.Text ?? string.Empty, Encoding.UTF8), part.Name);
                        continue;
                    }
                    // Files come back in plan order, so each File row takes its own ids' files in turn.
                    foreach (var _ in part.FileIds)
                    {
                        var file = files[next++];
                        content.Add(FileContent(file.TempPath, file.ContentType, file.Length), part.Name, file.Name);
                    }
                }
                return content;
            }
            catch
            {
                // Closes the file streams of the parts already added.
                content.Dispose();
                throw;
            }
        }

        private async Task<HttpContent> BuildBinaryFileAsync(
            HttpBodyPlan plan, WorkflowFileScope scope, WorkflowTempFiles tempFiles, CancellationToken ct)
        {
            var file = (await _files.ResolveAsync(plan.Files, scope, tempFiles, ct).ConfigureAwait(false))[0];
            return FileContent(file.TempPath, file.ContentType, file.Length);
        }

        private static async Task<HttpContent> BuildBase64Async(HttpBodyPlan plan, WorkflowTempFiles tempFiles, CancellationToken ct)
        {
            string path;
            long length;
            var target = tempFiles.CreateForWrite(out path);
            await using (target.ConfigureAwait(false))
            {
                length = await DecodeBase64Async(plan.Base64 ?? string.Empty, target, ct).ConfigureAwait(false);
            }
            return FileContent(path, plan.Base64MediaType ?? _octetStream, length);
        }

        /// <summary>Decodes base64 into <paramref name="target"/> in chunks, skipping whitespace. Returns the byte count.</summary>
        private static async Task<long> DecodeBase64Async(string base64, Stream target, CancellationToken ct)
        {
            const int charsPerChunk = 64 * 1024; // a multiple of 4
            var chars = new char[charsPerChunk];
            var bytes = new byte[charsPerChunk / 4 * 3];
            var filledChars = 0;
            long total = 0;

            async Task FlushAsync()
            {
                if (!Convert.TryFromBase64Chars(chars.AsSpan(0, filledChars), bytes, out var written))
                    throw HttpRequestBodyException.InvalidBase64();
                await target.WriteAsync(bytes.AsMemory(0, written), ct).ConfigureAwait(false);
                total += written;
                filledChars = 0;
            }

            foreach (var c in base64)
            {
                if (char.IsWhiteSpace(c)) continue;
                chars[filledChars++] = c;
                if (filledChars == charsPerChunk)
                    await FlushAsync().ConfigureAwait(false);
            }
            if (filledChars > 0)
                await FlushAsync().ConfigureAwait(false);
            return total;
        }

        private static StreamContent FileContent(string path, string mediaType, long length)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
            var content = new StreamContent(stream);
            content.Headers.ContentType = MediaTypeHeaderValue.TryParse(mediaType, out var parsed)
                ? parsed
                : new MediaTypeHeaderValue(_octetStream);
            content.Headers.ContentLength = length;
            return content;
        }
    }
}
