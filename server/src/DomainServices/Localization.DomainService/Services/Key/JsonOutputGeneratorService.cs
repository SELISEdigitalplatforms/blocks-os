using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System.Text;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// The JSON export: an indented bare array of <see cref="LanguageJsonModel"/>, one per key in the shared order,
    /// with only the exported languages' non-empty values. UTF-8 without a byte-order mark.
    /// </summary>
    public class JsonOutputGeneratorService : OutputGenerator
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private readonly ILogger<XlsxOutputGeneratorService> _logger;

        public JsonOutputGeneratorService()
        {
        }

        public JsonOutputGeneratorService(ILogger<XlsxOutputGeneratorService> logger)
        {
            _logger = logger;
        }

        /// <summary>Returns the file as a <see cref="MemoryStream"/> (positioned at 0) or a <see cref="string"/>, by <typeparamref name="T"/>; null on an error.</summary>
        public override Task<T> GenerateAsync<T>(List<BlocksLanguage> languageSettings, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            MemoryStream? stream = null;
            try
            {
                var cultures = new HashSet<string>(UilmExportRows.LanguageCodes(languageSettings), StringComparer.Ordinal);

                stream = new MemoryStream();
                using (var streamWriter = new StreamWriter(stream, Utf8NoBom, bufferSize: 64 * 1024, leaveOpen: true))
                using (var jsonWriter = new JsonTextWriter(streamWriter) { Formatting = Formatting.Indented })
                {
                    var serializer = JsonSerializer.CreateDefault();
                    jsonWriter.WriteStartArray();
                    foreach (var row in UilmExportRows.Order(resourceKeys, applications))
                    {
                        serializer.Serialize(jsonWriter, ToModel(row, cultures));
                    }
                    jsonWriter.WriteEndArray();
                }
                stream.Position = 0;

                if (typeof(T) == typeof(string))
                {
                    var json = Utf8NoBom.GetString(stream.GetBuffer(), 0, (int)stream.Length);
                    stream.Dispose();
                    return Task.FromResult((T)(object)json);
                }
                return Task.FromResult((T)(object)stream);
            }
            catch (Exception ex)
            {
                stream?.Dispose();
                _logger?.LogError("JsonOutputGeneratorService: GenerateAsync: Error: {ExMessage}", ex.Message);
                return Task.FromResult((T)(object)null);
            }
        }

        private static LanguageJsonModel ToModel(UilmExportRow row, HashSet<string> cultures)
        {
            var key = row.Key;
            return new LanguageJsonModel
            {
                _id = key.ItemId,
                ModuleId = key.ModuleId,
                Module = row.ModuleName,
                KeyName = key.KeyName,
                // Only the exported languages, without the "type" culture or empty values; a key without values has [].
                Resources = (key.Resources ?? [])
                    .Where(r => r != null
                        && !string.IsNullOrEmpty(r.Culture)
                        && cultures.Contains(r.Culture)
                        && !string.IsNullOrEmpty(r.Value))
                    .ToArray(),
                TenantId = key.TenantId,
                IsPartiallyTranslated = key.IsPartiallyTranslated,
                Routes = key.Routes
            };
        }
    }
}
