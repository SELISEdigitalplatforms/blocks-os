using Localization.DomainService.Shared.Utilities;
using System.Globalization;

namespace Localization.DomainService.Services
{
    /// <summary>The <c>uilm_&lt;fmt&gt;_&lt;yyyyMMddHHmmss&gt;.&lt;ext&gt;</c> export file names, stamped with UTC time.</summary>
    public static class UilmExportFileNames
    {
        private const string TimestampFormat = "yyyyMMddHHmmss";

        /// <summary>The formats the export produces; Xml and Text never did.</summary>
        public static bool IsSupported(OutputType outputType) =>
            outputType is OutputType.Json or OutputType.Xlsx or OutputType.Csv or OutputType.Xlf;

        /// <summary>
        /// The XLF zip's entry per language (spec #416 §6.6, A11): <c>messages.{short}.xlf</c>, <c>{short}</c> being the code
        /// before its first <c>-</c>; languages that share a short code (ignoring case) each use their full code instead.
        /// </summary>
        public static Dictionary<string, string> XlfEntryNames(IEnumerable<string> languageCodes)
        {
            ArgumentNullException.ThrowIfNull(languageCodes);
            var codes = languageCodes.Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.Ordinal).ToList();
            var shortCodeCounts = codes.GroupBy(ShortCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            return codes.ToDictionary(
                code => code,
                code => shortCodeCounts[ShortCode(code)] > 1 ? $"messages.{code}.xlf" : $"messages.{ShortCode(code)}.xlf",
                StringComparer.Ordinal);
        }

        private static string ShortCode(string code)
        {
            var dash = code.IndexOf('-', StringComparison.Ordinal);
            return dash > 0 ? code[..dash] : code;
        }

        public static string For(OutputType outputType, DateTime utcTime)
        {
            var (format, extension) = outputType switch
            {
                OutputType.Json => ("json", "json"),
                OutputType.Xlsx => ("xlsx", "xlsx"),
                OutputType.Csv => ("csv", "csv"),
                OutputType.Xlf => ("xlf", "zip"),
                _ => throw new ArgumentOutOfRangeException(nameof(outputType), outputType, "Not an export format."),
            };
            var utc = utcTime.Kind == DateTimeKind.Local ? utcTime.ToUniversalTime() : utcTime;
            return $"uilm_{format}_{utc.ToString(TimestampFormat, CultureInfo.InvariantCulture)}.{extension}";
        }
    }
}
