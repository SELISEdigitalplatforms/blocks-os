using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Logging;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// The XLF export without a template (spec #416 §6.6): a zip with one Angular-style <c>messages.{code}.xlf</c> per
    /// selected language, the default language included, each with one <c>&lt;file&gt;</c> per module and one
    /// <c>&lt;trans-unit id="{KeyName}"&gt;</c> per key, so the files import back unchanged.
    /// </summary>
    public class XlfOutputGeneratorService : OutputGenerator
    {
        private readonly ILogger<XlfOutputGeneratorService>? _logger;

        public XlfOutputGeneratorService()
        {
        }

        public XlfOutputGeneratorService(ILogger<XlfOutputGeneratorService> logger)
        {
            _logger = logger;
        }

        public override Task<T> GenerateAsync<T>(List<BlocksLanguage> languageSettings, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            return GenerateAsync<T>(languageSettings, applications, resourceKeys, defaultLanguage, null!);
        }

        public override Task<T> GenerateAsync<T>(List<BlocksLanguage> languageSettings, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage, Dictionary<string, Dictionary<string, string>> referenceTranslations)
        {
            try
            {
                var languages = languageSettings
                    .Select(x => x.LanguageCode)
                    .Where(x => !string.IsNullOrEmpty(x))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(x => x, StringComparer.Ordinal)
                    .ToList();
                var entryNames = UilmExportFileNames.XlfEntryNames(languages);
                var modules = resourceKeys
                    .GroupBy(x => x.ModuleId)
                    .Select(g => (Name: applications.FirstOrDefault(x => x.ItemId == g.Key)?.ModuleName ?? "Unknown", Keys: g.ToList()))
                    .ToList();
                // The default value is every entry's source: its markup check runs once per key, not once per language.
                var sources = new Dictionary<BlocksLanguageKey, IReadOnlyList<XNode>>(ReferenceEqualityComparer.Instance);
                foreach (var key in resourceKeys)
                {
                    sources.TryAdd(key, UilmXlfInlineContent.Nodes(Value(key, defaultLanguage)));
                }

                var zipStream = new MemoryStream();
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
                {
                    foreach (var language in languages)
                    {
                        Dictionary<string, string>? languageReferenceTranslations = null;
                        referenceTranslations?.TryGetValue(language, out languageReferenceTranslations);
                        var zipEntry = archive.CreateEntry(entryNames[language], CompressionLevel.Optimal);
                        using var entryStream = zipEntry.Open();
                        using var writer = XmlWriter.Create(entryStream, _writerSettings);
                        writer.WriteStartDocument();
                        writer.WriteStartElement("xliff", XliffNamespace);
                        writer.WriteAttributeString("version", "1.2");
                        writer.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");
                        foreach (var (moduleName, keys) in modules)
                        {
                            WriteFile(writer, defaultLanguage, language, moduleName, keys, sources, languageReferenceTranslations);
                        }
                        writer.WriteEndElement();
                        writer.WriteEndDocument();
                    }
                }

                zipStream.Position = 0;
                _logger?.LogInformation("XlfOutputGeneratorService: wrote {Count} language files", languages.Count);
                return Task.FromResult((T)(object)zipStream);
            }
#pragma warning disable CA1031 // the caller turns a null result into a failed export.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger?.LogError(ex, "XlfOutputGeneratorService: the XLF export could not be written");
                return Task.FromResult((T)(object)null!);
            }
        }

        private const string XliffNamespace = Import.UilmImportStreamParser.XliffNamespace;

        /// <summary>Indented UTF-8 without a byte order mark, as the export always wrote it.</summary>
        private static readonly XmlWriterSettings _writerSettings = new() { Indent = true, Encoding = new UTF8Encoding(false) };

        private static string? Value(BlocksLanguageKey key, string culture) => key.Resources?.FirstOrDefault(r => r?.Culture == culture)?.Value;

        private static void WriteFile(XmlWriter writer, string sourceLanguage, string targetLanguage, string moduleName, List<BlocksLanguageKey> resourceKeys,
            Dictionary<BlocksLanguageKey, IReadOnlyList<XNode>> sources, Dictionary<string, string>? referenceTranslations)
        {
            writer.WriteStartElement("file", XliffNamespace);
            writer.WriteAttributeString("source-language", sourceLanguage);
            writer.WriteAttributeString("target-language", targetLanguage);
            writer.WriteAttributeString("datatype", "plaintext");
            writer.WriteAttributeString("original", moduleName);
            writer.WriteAttributeString("product-name", "UILM");

            writer.WriteStartElement("header", XliffNamespace);
            writer.WriteElementString("note", XliffNamespace, "Exported from UILM Localization System");
            writer.WriteElementString("note", XliffNamespace, $"Module: {moduleName}");
            writer.WriteElementString("note", XliffNamespace, $"Target Language: {targetLanguage}");
            writer.WriteElementString("note", XliffNamespace, $"Export Date: {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}");
            writer.WriteEndElement();

            writer.WriteStartElement("body", XliffNamespace);
            foreach (var resourceKey in resourceKeys)
            {
                WriteTransUnit(writer, targetLanguage, moduleName, resourceKey, sources[resourceKey], referenceTranslations);
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        /// <summary>
        /// One key: <c>id</c> and <c>resname</c> are the key name; <c>&lt;source&gt;</c> is the default value, empty when
        /// there is none (A8); <c>&lt;target&gt;</c> the language's value with its state, or empty and needs-translation.
        /// </summary>
        private static void WriteTransUnit(XmlWriter writer, string targetLanguage, string moduleName, BlocksLanguageKey resourceKey,
            IReadOnlyList<XNode> source, Dictionary<string, string>? referenceTranslations)
        {
            var targetResource = resourceKey.Resources?.FirstOrDefault(r => r?.Culture == targetLanguage);
            var keyName = resourceKey.KeyName ?? string.Empty;

            string? targetValue = null;
            var targetState = "needs-translation";
            if (!string.IsNullOrEmpty(targetResource?.Value))
            {
                targetValue = targetResource.Value;
                targetState = resourceKey.IsPartiallyTranslated ? "needs-translation" : "translated";
            }
            else if (referenceTranslations != null && referenceTranslations.TryGetValue(keyName, out var refTranslation) && !string.IsNullOrEmpty(refTranslation))
            {
                targetValue = refTranslation;
                targetState = "translated";
            }

            writer.WriteStartElement("trans-unit", XliffNamespace);
            writer.WriteAttributeString("id", keyName);
            writer.WriteAttributeString("resname", keyName);
            WriteContent(writer, "source", null, source);
            WriteContent(writer, "target", targetState, UilmXlfInlineContent.Nodes(targetValue));

            writer.WriteElementString("note", XliffNamespace, $"Module: {moduleName}");
            if (resourceKey.Routes != null && resourceKey.Routes.Any())
            {
                writer.WriteElementString("note", XliffNamespace, $"Routes: {string.Join(", ", resourceKey.Routes)}");
            }
            if (targetResource != null && targetResource.CharacterLength > 0)
            {
                writer.WriteElementString("note", XliffNamespace, $"CharacterLength: {targetResource.CharacterLength}");
            }
            if (!string.IsNullOrEmpty(resourceKey.Context))
            {
                writer.WriteElementString("note", XliffNamespace, $"Context: {resourceKey.Context}");
            }
            writer.WriteEndElement();
        }

        /// <summary>A source or target element with the value's nodes (<see cref="UilmXlfInlineContent"/>).</summary>
        private static void WriteContent(XmlWriter writer, string name, string? state, IReadOnlyList<XNode> nodes)
        {
            writer.WriteStartElement(name, XliffNamespace);
            if (state is not null)
            {
                writer.WriteAttributeString("state", state);
            }
            foreach (var node in nodes)
            {
                node.WriteTo(writer);
            }
            writer.WriteEndElement();
        }
    }
}
