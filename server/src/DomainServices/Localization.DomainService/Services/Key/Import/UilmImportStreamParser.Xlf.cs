using System.Globalization;
using System.Text;
using System.Xml;

namespace Localization.DomainService.Services.Import
{
    /// <summary>
    /// The XLF settings of a review (spec #416 §6.1): the language of the file's translations and the one module every
    /// key goes to, an existing one (<see cref="ModuleId"/>) or one the import creates (<see cref="NewModuleName"/>).
    /// </summary>
    internal sealed class UilmImportXlfSettings
    {
        /// <summary>A project language code, in the project's spelling.</summary>
        public string Language { get; init; } = string.Empty;
        public string? ModuleId { get; init; }
        /// <summary>Trimmed, 1 to 50 characters.</summary>
        public string? NewModuleName { get; init; }
    }

    /// <summary>What the XLF parser needs besides the file: the review's settings and the project's default language.</summary>
    internal sealed class UilmImportXlfOptions
    {
        public UilmImportXlfSettings Settings { get; init; } = new();
        /// <summary>The project's default language; <c>&lt;source&gt;</c> is imported into it (A3).</summary>
        public string DefaultLanguage { get; init; } = string.Empty;
    }

    internal static partial class UilmImportStreamParser
    {
        /// <summary>The XLIFF 1.2 namespace; the root, its units and their source and target must be in it.</summary>
        internal const string XliffNamespace = "urn:oasis:names:tc:xliff:document:1.2";

        /// <summary>Elements nested deeper than this make the file invalid (the JSON reader's limit).</summary>
        internal const int MaxXlfDepth = 64;

        internal const string XlfDoctypeMessage = "The file must not contain a DOCTYPE.";
        internal const string XlfVersionMessage = "Only XLIFF 1.2 files can be imported.";

        /// <summary><c>&lt;target state&gt;</c> values that mark a translation as not final (§6.3).</summary>
        private static readonly HashSet<string> _partialStates = new(StringComparer.Ordinal)
        {
            "new", "needs-translation", "needs-adaptation", "needs-l10n",
            "needs-review-translation", "needs-review-adaptation", "needs-review-l10n",
        };

        /// <summary><c>&lt;target state&gt;</c> values of a final translation.</summary>
        private static readonly HashSet<string> _finalStates = new(StringComparer.Ordinal) { "translated", "final", "signed-off" };

        /// <summary>
        /// The secure reader settings for any XLF the service reads (an import, an export template): no DTD (a DOCTYPE
        /// fails the read), no resolver, so no entity is expanded and no external resource is fetched.
        /// </summary>
        internal static XmlReaderSettings XlfReaderSettings(bool useAsync = false) => new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreProcessingInstructions = true,
            IgnoreComments = true,
            IgnoreWhitespace = false,
            CloseInput = false,
            Async = useAsync,
        };

        /// <summary>
        /// Reads an XLIFF 1.2 file forward only, one <c>trans-unit</c> at a time (spec #416 §6.3): each unit is a row
        /// keyed by its <c>id</c>, in the review's module, with <c>&lt;source&gt;</c> as the default language's value and
        /// <c>&lt;target&gt;</c> as the review language's. <c>INVALID_FILE</c> for a DOCTYPE, malformed XML or a root
        /// that is not XLIFF 1.2; <c>TOO_MANY_KEYS</c> at unit <see cref="UilmImportLimits.MaxKeyRows"/> + 1.
        /// </summary>
        private static async Task<List<ParsedImportRow>> ParseXlfAsync(Stream stream, UilmImportXlfOptions? options, CancellationToken cancellationToken)
        {
            if (options is null)
            {
                // Only a review carries the language and module (A9): a direct XLF import never reaches here.
                throw new UilmImportException(UilmImportErrorCodes.XlfReviewRequired, 400);
            }

            var rows = new List<ParsedImportRow>();
            var seenRoot = false;
            using var reader = XmlReader.Create(stream, XlfReaderSettings(useAsync: true));
            try
            {
                while (await reader.ReadAsync().ConfigureAwait(false))
                {
                    if (reader.NodeType != XmlNodeType.Element)
                    {
                        continue;
                    }

                    RefuseDeepNesting(reader);
                    if (seenRoot)
                    {
                        await ReadIfUnitAsync(reader, rows, options, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    seenRoot = true;
                    if (!IsXliff12Root(reader))
                    {
                        throw Invalid(null, XlfVersionMessage);
                    }
                }
            }
            catch (XmlException ex)
            {
                throw XmlRefusal(ex, seenRoot);
            }

            return rows;
        }

        /// <summary>Reads the element the reader is on when it is a unit: <c>TOO_MANY_KEYS</c> at unit 50,001, before reading it.</summary>
        private static async Task ReadIfUnitAsync(XmlReader reader, List<ParsedImportRow> rows, UilmImportXlfOptions options, CancellationToken cancellationToken)
        {
            if (reader.LocalName != "trans-unit" || reader.NamespaceURI != XliffNamespace)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (rows.Count == UilmImportLimits.MaxKeyRows)
            {
                throw TooManyKeys();
            }
            rows.Add(await ReadUnitAsync(reader, rows.Count + 1, options).ConfigureAwait(false));
        }

        /// <summary>A DOCTYPE before the root, else malformed XML with its line and position (never a value of the file).</summary>
        private static UilmImportException XmlRefusal(XmlException ex, bool seenRoot) =>
            !seenRoot && IsDtdRefusal(ex)
                ? Invalid(null, XlfDoctypeMessage)
                : Invalid(null, string.Create(CultureInfo.InvariantCulture, $"The file is not valid XML (line {ex.LineNumber}, position {ex.LinePosition})."));

        /// <summary>A DOCTYPE is the only thing before the root that the prohibiting reader refuses with a DTD error.</summary>
        private static bool IsDtdRefusal(XmlException ex) => ex.Message.Contains("DTD", StringComparison.Ordinal);

        private static bool IsXliff12Root(XmlReader reader) =>
            reader.LocalName == "xliff"
            && reader.NamespaceURI == XliffNamespace
            && string.Equals(reader.GetAttribute("version")?.Trim(), "1.2", StringComparison.Ordinal);

        private static void RefuseDeepNesting(XmlReader reader)
        {
            if (reader.Depth >= MaxXlfDepth)
            {
                var line = reader as IXmlLineInfo;
                throw Invalid(null, string.Create(CultureInfo.InvariantCulture,
                    $"The file nests elements more than {MaxXlfDepth} levels deep (line {line?.LineNumber ?? 0}, position {line?.LinePosition ?? 0})."));
            }
        }

        /// <summary>Reads the unit the reader is on, up to its end element, into a row.</summary>
        private static async Task<ParsedImportRow> ReadUnitAsync(XmlReader reader, int rowIndex, UilmImportXlfOptions options)
        {
            var id = reader.GetAttribute("id")?.Trim();
            string? source = null;
            string? target = null;
            string? state = null;
            if (!reader.IsEmptyElement)
            {
                var depth = reader.Depth;
                while (await reader.ReadAsync().ConfigureAwait(false) && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
                {
                    // Only the unit's own source and target: those of <alt-trans> are suggestions, not the unit's text.
                    if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1 || reader.NamespaceURI != XliffNamespace)
                    {
                        RefuseDeepNestingIfElement(reader);
                        continue;
                    }
                    RefuseDeepNesting(reader);

                    if (reader.LocalName == "source")
                    {
                        source = await ReadContentAsync(reader).ConfigureAwait(false);
                    }
                    else if (reader.LocalName == "target")
                    {
                        state = reader.GetAttribute("state")?.Trim();
                        target = await ReadContentAsync(reader).ConfigureAwait(false);
                    }
                }
            }

            return XlfRow(rowIndex, id, source, target, state, options);
        }

        private static void RefuseDeepNestingIfElement(XmlReader reader)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                RefuseDeepNesting(reader);
            }
        }

        /// <summary>
        /// The row of one unit (§6.3). The review language is the default one: a non-empty target, else the source, is
        /// the default value. Another language: the source is the default value and the target that language's. An empty
        /// value is never written (the analyzer drops it), and an empty target says nothing about the flag either (C8).
        /// </summary>
        private static ParsedImportRow XlfRow(int rowIndex, string? id, string? source, string? target, string? state, UilmImportXlfOptions options)
        {
            var settings = options.Settings;
            var language = settings.Language;
            var defaultLanguage = string.IsNullOrWhiteSpace(options.DefaultLanguage) ? language : options.DefaultLanguage;
            var resources = new List<ParsedImportResource>(2);
            if (string.Equals(language, defaultLanguage, StringComparison.OrdinalIgnoreCase))
            {
                resources.Add(new ParsedImportResource { Culture = defaultLanguage, Value = string.IsNullOrEmpty(target) ? source : target });
            }
            else
            {
                resources.Add(new ParsedImportResource { Culture = defaultLanguage, Value = source });
                resources.Add(new ParsedImportResource { Culture = language, Value = target });
            }

            return new ParsedImportRow
            {
                RowIndex = rowIndex,
                KeyName = string.IsNullOrEmpty(id) ? null : id,
                ModuleId = settings.ModuleId,
                ModuleName = settings.ModuleId is null ? settings.NewModuleName : null,
                IsPartiallyTranslated = string.IsNullOrEmpty(target) ? null : PartialFlag(state),
                Resources = resources,
            };
        }

        private static bool? PartialFlag(string? state)
        {
            if (state is null) return null;
            if (_partialStates.Contains(state)) return true;
            if (_finalStates.Contains(state)) return false;
            return null;
        }

        /// <summary>
        /// The content of the <c>source</c> or <c>target</c> the reader is on, leaving the reader on its end element: the
        /// plain text (entities decoded) when it has no child element, otherwise its inner XML with inline elements as
        /// markup and text escaped (§6.3). Trimmed at the ends only.
        /// </summary>
        private static async Task<string> ReadContentAsync(XmlReader reader)
        {
            if (reader.IsEmptyElement)
            {
                return string.Empty;
            }

            var depth = reader.Depth;
            var text = new StringBuilder();
            var markup = new StringBuilder();
            var hasElements = false;
            while (await reader.ReadAsync().ConfigureAwait(false) && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        RefuseDeepNesting(reader);
                        hasElements = true;
                        AppendStartElement(markup, reader);
                        break;
                    case XmlNodeType.EndElement:
                        markup.Append("</").Append(reader.Name).Append('>');
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        var value = await reader.GetValueAsync().ConfigureAwait(false);
                        text.Append(value);
                        AppendEscapedText(markup, value);
                        break;
                }
            }

            return (hasElements ? markup : text).ToString().Trim();
        }

        /// <summary>An inline element as written: <c>&lt;x id="A"/&gt;</c>, attributes in file order.</summary>
        private static void AppendStartElement(StringBuilder markup, XmlReader reader)
        {
            var isEmpty = reader.IsEmptyElement;
            markup.Append('<').Append(reader.Name);
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    markup.Append(' ').Append(reader.Name).Append("=\"");
                    AppendEscaped(markup, reader.Value, attribute: true);
                    markup.Append('"');
                }
                while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
            markup.Append(isEmpty ? "/>" : ">");
        }

        private static void AppendEscapedText(StringBuilder markup, string value) => AppendEscaped(markup, value, attribute: false);

        /// <summary>Escapes what XML requires: <c>&amp;</c> and <c>&lt;</c>, plus <c>"</c> in an attribute.</summary>
        private static void AppendEscaped(StringBuilder builder, string value, bool attribute)
        {
            foreach (var c in value)
            {
                switch (c)
                {
                    case '&': builder.Append("&amp;"); break;
                    case '<': builder.Append("&lt;"); break;
                    case '"' when attribute: builder.Append("&quot;"); break;
                    default: builder.Append(c); break;
                }
            }
        }
    }
}
