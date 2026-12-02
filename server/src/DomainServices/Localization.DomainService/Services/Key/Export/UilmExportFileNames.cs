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
