using System.Xml;
using System.Xml.Linq;
using Localization.DomainService.Services.Import;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// How an XLF export writes a stored value into <c>&lt;source&gt;</c> or <c>&lt;target&gt;</c> (spec #416 §6.6,
    /// A13): as XML markup only when it is text plus XLIFF 1.2 inline elements and nothing else, so an imported
    /// <c>Hello &lt;x id="INTERPOLATION"/&gt;</c> goes back out as markup; any other value as escaped text, so a value
    /// can never change the file's structure.
    /// </summary>
    internal static class UilmXlfInlineContent
    {
        /// <summary>The XLIFF 1.2 inline elements.</summary>
        private static readonly HashSet<string> _inlineElements = new(StringComparer.Ordinal)
        {
            "x", "ph", "g", "bx", "ex", "bpt", "ept", "it", "mrk",
        };

        private static readonly XNamespace _xliff = UilmImportStreamParser.XliffNamespace;

        /// <summary>The nodes to add for the value: none for an empty value, its markup when allowed, else one text node.</summary>
        public static IReadOnlyList<XNode> Nodes(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return Array.Empty<XNode>();
            }

            var markup = value.Contains('<', StringComparison.Ordinal) ? Markup(value) : null;
            if (markup is null)
            {
                return new XNode[] { new XText(value) };
            }

            // The empty text first makes the content mixed, so an indented save keeps it on one line as stored.
            var nodes = new List<XNode>(markup.Count + 1) { new XText(string.Empty) };
            nodes.AddRange(markup);
            return nodes;
        }

        /// <summary>Replaces the element's content with the value as <see cref="Nodes"/> writes it.</summary>
        public static void SetContent(XElement element, string? value)
        {
            element.RemoveNodes();
            element.Add(Nodes(value));
        }

        /// <summary>The value's nodes when it is text plus inline elements only (at least one), otherwise null.</summary>
        private static List<XNode>? Markup(string value)
        {
            XElement wrapper;
            try
            {
                // The value inside an XLIFF element, read with the import's secure settings: no DTD, no resolver.
                using var reader = XmlReader.Create(
                    new StringReader("<r xmlns=\"" + UilmImportStreamParser.XliffNamespace + "\">" + value + "</r>"),
                    PreservingSettings());
                wrapper = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            }
            catch (XmlException)
            {
                return null;
            }

            var nodes = wrapper.Nodes().ToList();
            if (!nodes.Any(n => n is XElement) || !wrapper.DescendantNodes().All(IsAllowed))
            {
                return null;
            }

            foreach (var node in nodes)
            {
                node.Remove();
            }
            return nodes;
        }

        /// <summary>Comments, processing instructions and CDATA stay in the value so they can refuse it.</summary>
        private static XmlReaderSettings PreservingSettings()
        {
            var settings = UilmImportStreamParser.XlfReaderSettings();
            settings.IgnoreComments = false;
            settings.IgnoreProcessingInstructions = false;
            return settings;
        }

        private static bool IsAllowed(XNode node) => node switch
        {
            XCData => false,
            XText => true,
            XElement element => element.Name.Namespace == _xliff
                && _inlineElements.Contains(element.Name.LocalName)
                && !element.Attributes().Any(a => a.IsNamespaceDeclaration || a.Name.Namespace != XNamespace.None),
            _ => false,
        };
    }
}
