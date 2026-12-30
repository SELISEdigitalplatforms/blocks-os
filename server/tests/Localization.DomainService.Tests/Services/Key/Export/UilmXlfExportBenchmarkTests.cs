using System.Diagnostics;
using System.Globalization;
using FluentAssertions;
using Localization.DomainService.Services;
using Localization.DomainService.Tests.Services.Key.Import;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;
using BlocksLanguage = Localization.DomainService.Repositories.BlocksLanguage;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using BlocksLanguageModule = Localization.DomainService.Repositories.BlocksLanguageModule;
using Resource = Localization.DomainService.Services.Resource;

namespace Localization.DomainService.Tests.Services.Key.Export
{
    /// <summary>
    /// #416 §5 (C14): the generated XLF export of 20,000 keys in 5 languages (<c>en-US</c> and the placeholder codes
    /// <c>c1</c>–<c>c4</c>), in 20 modules, median of 3 warm runs after one warm-up. Run in Release with
    /// <c>BLOCKS_UILM_IMPORT_PERF=1 dotnet test server/tests/Localization.DomainService.Tests -c Release --filter "Category=UilmXlfExportPerf"</c>;
    /// the same test on the code before #416 gave the "before" time the budget (120%) is taken from.
    /// </summary>
    public sealed class UilmXlfExportBenchmarkTests
    {
        private const int Keys = 20_000;
        private const int Modules = 20;
        private const int Runs = 3;
        private static readonly string[] _cultures = { "en-US", "c1", "c2", "c3", "c4" };
        private readonly ITestOutputHelper _output;

        public UilmXlfExportBenchmarkTests(ITestOutputHelper output) => _output = output;

        [UilmImportPerfTheory]
        [Trait("Category", "UilmXlfExportPerf")]
        [InlineData("G-20k-5")]
        public async Task Generated_xlf_export(string workload)
        {
            var languages = _cultures.Select(c => new BlocksLanguage { LanguageCode = c, LanguageName = c }).ToList();
            var modules = Enumerable.Range(0, Modules).Select(m => new BlocksLanguageModule { ItemId = "m" + m, ModuleName = "module-" + m }).ToList();
            var keys = Enumerable.Range(0, Keys).Select(k => new BlocksLanguageKey
            {
                ItemId = "k" + k,
                KeyName = "key." + k.ToString("D6", CultureInfo.InvariantCulture),
                ModuleId = "m" + (k % Modules),
                Resources = _cultures.Select(c => new Resource { Culture = c, Value = $"{c} value {k} with some words" }).ToArray(),
                Routes = new List<string> { "/home" },
            }).ToList();
            var generator = new XlfOutputGeneratorService(NullLogger<XlfOutputGeneratorService>.Instance);

            async Task<double> Once()
            {
                var stopwatch = Stopwatch.StartNew();
                using var zip = await generator.GenerateAsync<MemoryStream>(languages, modules, keys, "en-US");
                stopwatch.Stop();
                zip.Should().NotBeNull();
                return stopwatch.Elapsed.TotalMilliseconds;
            }

            await Once();
            var times = new List<double>();
            for (var run = 0; run < Runs; run++)
            {
                times.Add(await Once());
            }
            times.Sort();
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"BENCH|{workload}|{Keys}|{_cultures.Length}|xlf-export|{times[Runs / 2]:F0}|runs {string.Join(',', times.Select(t => t.ToString("F0", CultureInfo.InvariantCulture)))}"));
        }
    }
}
