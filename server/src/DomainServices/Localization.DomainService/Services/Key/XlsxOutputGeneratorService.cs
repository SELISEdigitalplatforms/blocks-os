using ClosedXML.Excel;
using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Logging;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// The XLSX export: sheet <c>Resources</c> with the CSV's columns, columns A-B hidden and row 1 frozen, one row per
    /// key in the shared order. A value longer than Excel's cell limit fails the export with <c>XLSX_CELL_TOO_LONG</c>
    /// instead of being truncated. The caller disposes the returned workbook.
    /// </summary>
    public class XlsxOutputGeneratorService : OutputGenerator
    {
        private readonly ILogger<XlsxOutputGeneratorService> _logger;

        public XlsxOutputGeneratorService()
        {

        }
        public XlsxOutputGeneratorService(
            ILogger<XlsxOutputGeneratorService> logger)
        {
            _logger = logger;
        }

        public override Task<T> GenerateAsync<T>(List<BlocksLanguage> languageSettings, List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            XLWorkbook? workbook = null;
            try
            {
                _logger?.LogInformation("++ Started XlsxOutputGeneratorService: GenerateAsync(Stream outputStream)...");
                int row = 1, column = 1;

                workbook = new XLWorkbook() { Author = "SELISE Digital Platforms" };

                IXLWorksheet worksheet = workbook.Worksheets.Add("Resources");
                worksheet.ColumnWidth = 40;

                //create all the required columns
                worksheet.Cell(row, column++).Value = "ItemId";
                worksheet.Cell(row, column++).Value = "ModuleId";
                worksheet.Cell(row, column++).Value = "Module";
                worksheet.Cell(row, column++).Value = "KeyName";

                // Use all language codes from BlocksLanguage collection
                IEnumerable<string> indentifiers = UilmExportRows.LanguageCodes(languageSettings);

                HandleLanguagesColumnName(row, column, worksheet, indentifiers, defaultLanguage);

                row++;
                column = 1;

                AssignCellValues(ref row, ref column, worksheet, indentifiers, applications, resourceKeys, defaultLanguage);

                HideColumns(worksheet);

                return Task.FromResult((T)(object)workbook);
            }
            catch (UilmExportException)
            {
                // An expected failure (a value Excel cannot hold): the worker reports its code.
                workbook?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                workbook?.Dispose();
                _logger?.LogError("XlsxOutputGeneratorService: GenerateAsync(Stream outputStream) Error: {ExMessage}", ex.Message);
                return Task.FromResult((T)(object)null);
            }
        }

        private static void HideColumns(IXLWorksheet worksheet)
        {
            for (int i = 1; i <= 2; i++)
            {
                IXLColumn xlcol = worksheet.Column(i);
                xlcol.Hide();
            }

            worksheet.SheetView.FreezeRows(1);
        }

        private static void AssignCellValues(ref int row, ref int column, IXLWorksheet worksheet, IEnumerable<string> indentifiers, List<BlocksLanguageModule> applications, List<BlocksLanguageKey> resourceKeys, string defaultLanguage)
        {
            foreach (var exportRow in UilmExportRows.Order(resourceKeys, applications))
            {
                var resourceKey = exportRow.Key;

                worksheet.Cell(row, column++).Value = resourceKey.ItemId;
                worksheet.Cell(row, column++).Value = resourceKey.ModuleId;
                worksheet.Cell(row, column++).Value = exportRow.ModuleName;
                worksheet.Cell(row, column++).Value = resourceKey.KeyName;

                foreach (string language in indentifiers)
                {
                    Resource currentLanguageResource = resourceKey.Resources?.FirstOrDefault(resource => resource != null && resource.Culture == language);
                    string resourceValue = currentLanguageResource?.Value ?? "";
                    if (resourceValue.Length > UilmExportErrorCodes.XlsxMaxCellLength)
                    {
                        throw new UilmExportException(UilmExportErrorCodes.XlsxCellTooLong,
                            UilmExportErrorCodes.CellTooLongMessage(exportRow.ModuleName, resourceKey.KeyName, language));
                    }

                    worksheet.Cell(row, column++).Value = resourceValue;
                    if (language != defaultLanguage)
                    {
                        worksheet.Cell(row, column++).Value = currentLanguageResource?.CharacterLength;
                    }
                }
                column = 1;
                row++;
            }
        }

        private static void HandleLanguagesColumnName(int row, int column, IXLWorksheet worksheet, IEnumerable<string> indentifiers, string defaultLanguage)
        {
            foreach (string language in indentifiers)
            {
                worksheet.Cell(row, column++).Value = language;
                if (language != defaultLanguage)
                {
                    worksheet.Cell(row, column++).Value = language + "_CharacterLength";
                }
            }
        }
    }
}