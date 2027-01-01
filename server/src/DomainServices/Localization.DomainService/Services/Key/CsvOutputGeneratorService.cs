using CsvHelper;
using CsvHelper.Configuration;
using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// The CSV export: <c>ItemId, ModuleId, Module, KeyName</c>, then per language (ordinal) <c>&lt;code&gt;</c> and,
    /// except for the default language, <c>&lt;code&gt;_CharacterLength</c>. One row per key in the shared order; a
    /// missing value is an empty cell. UTF-8 with a byte-order mark, so Excel reads non-Latin text.
    /// </summary>
    public class CsvOutputGeneratorService : OutputGenerator
    {
        private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

        private readonly ILogger<CsvOutputGeneratorService> _logger;

        public CsvOutputGeneratorService()
        {

        }

        /// <summary>
        /// A field that starts with <c>=</c>, <c>@</c>, <c>+</c>, <c>-</c>, a tab or a carriage return is written quoted with
        /// a leading <c>'</c>, so a spreadsheet opens it as text and runs no formula (spec F7). The CSV import removes that
        /// <c>'</c> again, so an exported file imports back to the stored values.
        /// </summary>
        internal static CsvConfiguration WriterConfiguration { get; } = new(CultureInfo.InvariantCulture)
        {
            InjectionOptions = InjectionOptions.Escape,
        };

        public CsvOutputGeneratorService(ILogger<CsvOutputGeneratorService> logger)
        {
            _logger = logger;
        }

        /// <summary>Returns the file as a <see cref="MemoryStream"/> positioned at 0; null on an error.</summary>
        public override Task<T> GenerateAsync<T>(List<BlocksLanguage> languageSettings, List<BlocksLanguageModule> applications, List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            MemoryStream? stream = null;
            try
            {
                var identifiers = UilmExportRows.LanguageCodes(languageSettings);

                stream = new MemoryStream();
                using (var writer = new StreamWriter(stream, Utf8WithBom, bufferSize: 64 * 1024, leaveOpen: true))
                using (var csv = new CsvWriter(writer, WriterConfiguration, leaveOpen: true))
                {
                    csv.WriteField("ItemId");
                    csv.WriteField("ModuleId");
                    csv.WriteField("Module");
                    csv.WriteField("KeyName");

                    foreach (string identifier in identifiers)
                    {
                        csv.WriteField(identifier);
                        if (identifier != defaultLanguage)
                        {
                            csv.WriteField(identifier + "_CharacterLength");
                        }
                    }

                    csv.NextRecord();

                    foreach (var row in UilmExportRows.Order(resourceKeys, applications))
                    {
                        var item = row.Key;
                        csv.WriteField(item.ItemId);
                        csv.WriteField(item.ModuleId);
                        csv.WriteField(row.ModuleName);
                        csv.WriteField(item.KeyName);

                        foreach (string identifier in identifiers)
                        {
                            // A key stored without resources is written with empty cells.
                            var resource = item.Resources?.FirstOrDefault(x => x != null && x.Culture == identifier);
                            csv.WriteField(resource?.Value);

                            if (identifier != defaultLanguage)
                            {
                                csv.WriteField(resource?.CharacterLength);
                            }
                        }

                        csv.NextRecord();
                    }
                }

                stream.Position = 0;
                return Task.FromResult((T)(object)stream);
            }
            catch (Exception ex)
            {
                stream?.Dispose();
                _logger?.LogError("CsvOutputGeneratorService: GenerateAsync: Error: {ExMessage}", ex.Message);
                return Task.FromResult((T)(object)null);
            }
        }
    }
}
