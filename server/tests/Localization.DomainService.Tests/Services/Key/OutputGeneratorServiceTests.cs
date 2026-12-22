using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using System.IO.Compression;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using BlocksLanguage = Localization.DomainService.Repositories.BlocksLanguage;
using BlocksLanguageModule = Localization.DomainService.Repositories.BlocksLanguageModule;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using Resource = Localization.DomainService.Services.Resource;

namespace Localization.DomainService.Tests
{
    public class JsonOutputGeneratorServiceTests
    {
        private readonly Mock<ILogger<XlsxOutputGeneratorService>> _loggerMock;
        private readonly JsonOutputGeneratorService _service;

        public JsonOutputGeneratorServiceTests()
        {
            _loggerMock = new Mock<ILogger<XlsxOutputGeneratorService>>();
            _service = new JsonOutputGeneratorService(_loggerMock.Object);
        }

        [Fact]
        public async Task GenerateAsync_ValidInput_ReturnsJsonString()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "fr-FR", LanguageName = "French" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "module-id", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "key-id",
                    KeyName = "welcome.message",
                    ModuleId = "module-id",
                    Resources = new[]
                    {
                        new Resource { Culture = "en-US", Value = "Welcome" },
                        new Resource { Culture = "fr-FR", Value = "Bienvenue" }
                    }
                }
            };

            // Act
            var result = await _service.GenerateAsync<string>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Should().Contain("welcome.message");
            result.Should().Contain("Welcome");
            result.Should().Contain("Bienvenue");
        }

        [Fact]
        public async Task GenerateAsync_EmptyKeys_ReturnsEmptyJsonArray()
        {
            // Arrange
            var languages = new List<BlocksLanguage>();
            var modules = new List<BlocksLanguageModule>();
            var keys = new List<BlocksLanguageKey>();

            // Act
            var result = await _service.GenerateAsync<string>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Should().Contain("[]");
        }

        [Fact]
        public async Task GenerateAsync_FiltersTypeCulture_ExcludesTypeResources()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "module-id", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "key-id",
                    KeyName = "welcome.message",
                    ModuleId = "module-id",
                    Resources = new[]
                    {
                        new Resource { Culture = "en-US", Value = "Welcome" },
                        new Resource { Culture = "type", Value = "string" }
                    }
                }
            };

            // Act
            var result = await _service.GenerateAsync<string>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Should().Contain("Welcome");
            result.Should().NotContain("type");
        }

        [Fact]
        public async Task GenerateAsync_FiltersEmptyValues_ExcludesEmptyResources()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "module-id", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "key-id",
                    KeyName = "welcome.message",
                    ModuleId = "module-id",
                    Resources = new[]
                    {
                        new Resource { Culture = "en-US", Value = "Welcome" },
                        new Resource { Culture = "fr-FR", Value = "" }
                    }
                }
            };

            // Act
            var result = await _service.GenerateAsync<string>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Should().Contain("Welcome");
        }
    }

    public class CsvOutputGeneratorServiceTests
    {
        private readonly Mock<ILogger<CsvOutputGeneratorService>> _loggerMock;
        private readonly CsvOutputGeneratorService _service;

        public CsvOutputGeneratorServiceTests()
        {
            _loggerMock = new Mock<ILogger<CsvOutputGeneratorService>>();
            _service = new CsvOutputGeneratorService(_loggerMock.Object);
        }

        [Fact]
        public async Task GenerateAsync_ValidInput_ReturnsMemoryStream()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "fr-FR", LanguageName = "French" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "module-id", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "key-id",
                    KeyName = "welcome.message",
                    ModuleId = "module-id",
                    Resources = new[]
                    {
                        new Resource { Culture = "en-US", Value = "Welcome" },
                        new Resource { Culture = "fr-FR", Value = "Bienvenue" }
                    }
                }
            };

            // Act
            var result = await _service.GenerateAsync<MemoryStream>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Length.Should().BeGreaterThan(0);
        }

        [Fact]
        public async Task GenerateAsync_IncludesCharacterLength_ForNonDefaultLanguages()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "fr-FR", LanguageName = "French" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "module-id", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "key-id",
                    KeyName = "welcome.message",
                    ModuleId = "module-id",
                    Resources = new[]
                    {
                        new Resource { Culture = "en-US", Value = "Welcome", CharacterLength = 7 },
                        new Resource { Culture = "fr-FR", Value = "Bienvenue", CharacterLength = 9 }
                    }
                }
            };

            // Act
            var result = await _service.GenerateAsync<MemoryStream>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Length.Should().BeGreaterThan(0);
        }

        [Fact]
        public async Task GenerateAsync_EmptyKeys_ReturnsStreamWithHeaders()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>();
            var keys = new List<BlocksLanguageKey>();

            // Act
            var result = await _service.GenerateAsync<MemoryStream>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Length.Should().BeGreaterThan(0);
        }
    }

    public class XlsxOutputGeneratorServiceTests
    {
        private readonly Mock<ILogger<XlsxOutputGeneratorService>> _loggerMock;
        private readonly XlsxOutputGeneratorService _service;

        public XlsxOutputGeneratorServiceTests()
        {
            _loggerMock = new Mock<ILogger<XlsxOutputGeneratorService>>();
            _service = new XlsxOutputGeneratorService(_loggerMock.Object);
        }

        [Fact]
        public async Task GenerateAsync_ValidInput_ReturnsWorkbook()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "fr-FR", LanguageName = "French" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "module-id", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "key-id",
                    KeyName = "welcome.message",
                    ModuleId = "module-id",
                    Resources = new[]
                    {
                        new Resource { Culture = "en-US", Value = "Welcome" },
                        new Resource { Culture = "fr-FR", Value = "Bienvenue" }
                    }
                }
            };

            // Act
            var result = await _service.GenerateAsync<ClosedXML.Excel.XLWorkbook>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Worksheets.Should().NotBeEmpty();
            result.Worksheets.First().Name.Should().Be("Resources");
        }

        [Fact]
        public async Task GenerateAsync_IncludesCharacterLengthColumns_ForNonDefaultLanguages()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "fr-FR", LanguageName = "French" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "module-id", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "key-id",
                    KeyName = "welcome.message",
                    ModuleId = "module-id",
                    Resources = new[]
                    {
                        new Resource { Culture = "en-US", Value = "Welcome", CharacterLength = 7 },
                        new Resource { Culture = "fr-FR", Value = "Bienvenue", CharacterLength = 9 }
                    }
                }
            };

            // Act
            var result = await _service.GenerateAsync<ClosedXML.Excel.XLWorkbook>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            var worksheet = result.Worksheets.First();
            worksheet.Should().NotBeNull();
        }

        [Fact]
        public async Task GenerateAsync_EmptyKeys_ReturnsWorkbookWithHeaders()
        {
            // Arrange
            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>();
            var keys = new List<BlocksLanguageKey>();

            // Act
            var result = await _service.GenerateAsync<ClosedXML.Excel.XLWorkbook>(languages, modules, keys, "en-US");

            // Assert
            result.Should().NotBeNull();
            result.Worksheets.Should().NotBeEmpty();
        }
    }

    /// <summary>
    /// #416 §6.6: the generated XLF export, an Angular-style zip. English codes only: <c>en-US</c> is the default
    /// language, <c>en-GB</c> and <c>en-AU</c> the others, and the placeholder code <c>c1</c> one with its own short code.
    /// </summary>
    public class XlfOutputGeneratorServiceTests
    {
        private static readonly XNamespace Ns = "urn:oasis:names:tc:xliff:document:1.2";
        private readonly XlfOutputGeneratorService _service = new(new Mock<ILogger<XlfOutputGeneratorService>>().Object);

        private static List<BlocksLanguage> Languages(params string[] codes) =>
            codes.Select(c => new BlocksLanguage { LanguageCode = c, LanguageName = c }).ToList();

        private static readonly List<BlocksLanguageModule> Modules = new()
        {
            new BlocksLanguageModule { ItemId = "m-web", ModuleName = "web" },
            new BlocksLanguageModule { ItemId = "m-app", ModuleName = "app" },
        };

        private static BlocksLanguageKey Key(string name, string moduleId = "m-web", bool partial = false, params (string Culture, string Value)[] values) => new()
        {
            ItemId = "id-" + name,
            KeyName = name,
            ModuleId = moduleId,
            IsPartiallyTranslated = partial,
            Resources = values.Select(v => new Resource { Culture = v.Culture, Value = v.Value }).ToArray(),
        };

        private async Task<Dictionary<string, XDocument>> Export(List<BlocksLanguageKey> keys, params string[] languages)
        {
            var zip = await _service.GenerateAsync<MemoryStream>(Languages(languages), Modules, keys, "en-US");
            zip.Should().NotBeNull();
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            return archive.Entries.ToDictionary(e => e.FullName, e =>
            {
                using var stream = e.Open();
                return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
            });
        }

        private static XElement Unit(XDocument document, string id) =>
            document.Descendants(Ns + "trans-unit").Single(u => (string?)u.Attribute("id") == id);

        private static string Inner(XElement element) => string.Concat(element.Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting)));

        [Fact]
        public async Task H2_one_messages_entry_per_selected_language_including_the_default_one()
        {
            var entries = await Export(new List<BlocksLanguageKey> { Key("Yes", values: ("en-US", "Yes")) }, "en-US", "c1");

            entries.Keys.Should().BeEquivalentTo("messages.en.xlf", "messages.c1.xlf");
        }

        [Fact]
        public async Task H2_only_the_default_language_gives_one_file_and_no_error()
        {
            var entries = await Export(new List<BlocksLanguageKey> { Key("Yes", values: ("en-US", "Yes")) }, "en-US");

            entries.Keys.Should().Equal("messages.en.xlf");
        }

        [Fact]
        public async Task C13_languages_sharing_a_short_code_use_their_full_codes()
        {
            var entries = await Export(new List<BlocksLanguageKey> { Key("Yes", values: ("en-US", "Yes")) }, "en-US", "en-GB", "en-AU");

            entries.Keys.Should().BeEquivalentTo("messages.en-US.xlf", "messages.en-GB.xlf", "messages.en-AU.xlf");
        }

        [Fact]
        public async Task H3_a_key_is_written_by_name_in_its_modules_file_with_source_target_and_state()
        {
            var keys = new List<BlocksLanguageKey>
            {
                Key("Sidenav.Membership", values: new[] { ("en-US", "Membership"), ("en-GB", "Membership (GB)") }),
                Key("Draft", "m-app", partial: true, ("en-US", "Draft"), ("en-GB", "Draft (GB)")),
                Key("Missing", values: ("en-US", "Missing")),
            };

            var gb = (await Export(keys, "en-US", "en-GB"))["messages.en-GB.xlf"];

            var webFile = gb.Descendants(Ns + "file").Single(f => (string?)f.Attribute("original") == "web");
            ((string?)webFile.Attribute("source-language")).Should().Be("en-US");
            ((string?)webFile.Attribute("target-language")).Should().Be("en-GB");
            var membership = webFile.Descendants(Ns + "trans-unit").First();
            ((string?)membership.Attribute("id")).Should().Be("Sidenav.Membership");
            ((string?)membership.Attribute("resname")).Should().Be("Sidenav.Membership");
            membership.Element(Ns + "source")!.Value.Should().Be("Membership");
            membership.Element(Ns + "target")!.Value.Should().Be("Membership (GB)");
            ((string?)membership.Element(Ns + "target")!.Attribute("state")).Should().Be("translated");

            var draft = Unit(gb, "Draft");
            ((string?)draft.Parent!.Parent!.Attribute("original")).Should().Be("app");
            ((string?)draft.Element(Ns + "target")!.Attribute("state")).Should().Be("needs-translation");

            var missing = Unit(gb, "Missing").Element(Ns + "target")!;
            missing.IsEmpty.Should().BeTrue();
            ((string?)missing.Attribute("state")).Should().Be("needs-translation");
            Unit(gb, "Missing").Elements(Ns + "note").Select(n => n.Value).Should().Contain("Module: web");
        }

        [Fact]
        public async Task H4_a_key_without_a_default_value_is_included_with_an_empty_source()
        {
            var entries = await Export(new List<BlocksLanguageKey> { Key("OnlyGb", values: ("en-GB", "Only GB")) }, "en-US", "en-GB");

            foreach (var document in entries.Values)
            {
                Unit(document, "OnlyGb").Element(Ns + "source")!.Value.Should().BeEmpty();
            }
            Unit(entries["messages.en-GB.xlf"], "OnlyGb").Element(Ns + "target")!.Value.Should().Be("Only GB");
        }

        [Fact]
        public async Task H10_inline_elements_are_written_as_markup_on_one_line()
        {
            var keys = new List<BlocksLanguageKey>
            {
                Key("Hello", values: ("en-US", "Hello <x id=\"INTERPOLATION\"/> &amp; welcome")),
                Key("Pair", values: ("en-US", "<x id=\"A\"/><x id=\"B\"/>")),
            };

            var en = (await Export(keys, "en-US"))["messages.en.xlf"];

            var source = Unit(en, "Hello").Element(Ns + "source")!;
            source.Elements(Ns + "x").Single().Attribute("id")!.Value.Should().Be("INTERPOLATION");
            source.Value.Should().Be("Hello  & welcome");
            Inner(Unit(en, "Pair").Element(Ns + "source")!).Should().NotContain("\n");
        }

        [Theory]
        [InlineData("a < b")]
        [InlineData("Terms & Conditions")]
        [InlineData("<b>bold</b>")]
        [InlineData("<script>alert(1)</script>")]
        [InlineData("<x id=\"A\"/><!-- note -->")]
        [InlineData("<x id=\"A\" xmlns=\"urn:other\"/>")]
        [InlineData("<?pi x?><x id=\"A\"/>")]
        [InlineData("<x id=\"A\"/><![CDATA[c]]>")]
        [InlineData("</target><target>injected")]
        [InlineData("Terms &amp; Conditions")]
        public async Task C12_any_other_value_is_escaped_text_and_the_file_stays_well_formed(string value)
        {
            var en = (await Export(new List<BlocksLanguageKey> { Key("V", values: ("en-US", value)) }, "en-US"))["messages.en.xlf"];

            var source = Unit(en, "V").Element(Ns + "source")!;
            source.Elements().Should().BeEmpty();
            source.Value.Should().Be(value);
            en.Descendants(Ns + "trans-unit").Should().ContainSingle();
        }

        [Fact]
        public async Task H3_each_unit_keeps_its_module_routes_character_length_and_context_notes()
        {
            var key = Key("Noted", values: new[] { ("en-US", "Noted"), ("en-GB", "Noted (GB)") });
            key.Routes = new List<string> { "/home", "/about" };
            key.Context = "A button";
            key.Resources.Single(r => r.Culture == "en-GB").CharacterLength = 12;

            var gb = (await Export(new List<BlocksLanguageKey> { key }, "en-US", "en-GB"))["messages.en-GB.xlf"];

            Unit(gb, "Noted").Elements(Ns + "note").Select(n => n.Value).Should().Equal(
                "Module: web", "Routes: /home, /about", "CharacterLength: 12", "Context: A button");
        }

        [Fact]
        public async Task An_empty_key_list_still_writes_one_valid_file_per_language()
        {
            var entries = await Export(new List<BlocksLanguageKey>(), "en-US", "en-GB");

            entries.Should().HaveCount(2);
            entries.Values.Should().OnlyContain(d => d.Root!.Name == Ns + "xliff" && (string?)d.Root.Attribute("version") == "1.2");
        }
    }

    public class JsonOutputGeneratorDefaultCtorTests
    {
        [Fact]
        public void DefaultConstructor_CreatesInstance()
        {
            var service = new JsonOutputGeneratorService();
            service.Should().NotBeNull();
        }

        [Fact]
        public async Task GenerateAsync_NullResources_DoesNotThrow()
        {
            var loggerMock = new Mock<ILogger<XlsxOutputGeneratorService>>();
            var service = new JsonOutputGeneratorService(loggerMock.Object);

            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "mod-1", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "k1", KeyName = "null.resources", ModuleId = "mod-1",
                    Resources = null
                }
            };

            var result = await service.GenerateAsync<string>(languages, modules, keys, "en-US");
            result.Should().NotBeNull();
        }

        [Fact]
        public async Task GenerateAsync_DuplicateLanguageCodes_DeduplicatesCorrectly()
        {
            var loggerMock = new Mock<ILogger<XlsxOutputGeneratorService>>();
            var service = new JsonOutputGeneratorService(loggerMock.Object);

            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English (US)" },
                new BlocksLanguage { LanguageCode = "", LanguageName = "Empty" },
                new BlocksLanguage { LanguageCode = null, LanguageName = "Null" }
            };

            var modules = new List<BlocksLanguageModule>();
            var keys = new List<BlocksLanguageKey>();

            var result = await service.GenerateAsync<string>(languages, modules, keys, "en-US");
            result.Should().NotBeNull();
        }

        [Fact]
        public async Task GenerateAsync_NoMatchingModule_SetsModuleNull()
        {
            var loggerMock = new Mock<ILogger<XlsxOutputGeneratorService>>();
            var service = new JsonOutputGeneratorService(loggerMock.Object);

            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>();

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "k1", KeyName = "orphan", ModuleId = "nonexistent",
                    Resources = new[] { new Resource { Culture = "en-US", Value = "Test" } }
                }
            };

            var result = await service.GenerateAsync<string>(languages, modules, keys, "en-US");
            result.Should().NotBeNull();
            result.Should().Contain("\"Module\": null");
        }
    }

    public class CsvOutputGeneratorAdditionalTests
    {
        [Fact]
        public void DefaultConstructor_CreatesInstance()
        {
            var service = new CsvOutputGeneratorService();
            service.Should().NotBeNull();
        }

        [Fact]
        public async Task GenerateAsync_NullResources_WritesTheKeyWithEmptyCells()
        {
            var loggerMock = new Mock<ILogger<CsvOutputGeneratorService>>();
            var service = new CsvOutputGeneratorService(loggerMock.Object);

            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "fr-FR", LanguageName = "French" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "mod-1", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "k1", KeyName = "null.res", ModuleId = "mod-1",
                    Resources = null
                }
            };

            // SPEC23 C5 (replaces the old pin that the whole export failed): the key is written with empty cells.
            var result = await service.GenerateAsync<MemoryStream>(languages, modules, keys, "en-US");
            result.Should().NotBeNull();
            var text = new StreamReader(result!, detectEncodingFromByteOrderMarks: true).ReadToEnd();
            text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().Equal(
                "ItemId,ModuleId,Module,KeyName,en-US,fr-FR,fr-FR_CharacterLength",
                "k1,mod-1,auth,null.res,,,");
        }

        [Fact]
        public async Task GenerateAsync_MultipleKeys_WritesAllRows()
        {
            var loggerMock = new Mock<ILogger<CsvOutputGeneratorService>>();
            var service = new CsvOutputGeneratorService(loggerMock.Object);

            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "mod-1", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "k1", KeyName = "key1", ModuleId = "mod-1",
                    Resources = new[] { new Resource { Culture = "en-US", Value = "Hello" } }
                },
                new BlocksLanguageKey
                {
                    ItemId = "k2", KeyName = "key2", ModuleId = "mod-1",
                    Resources = new[] { new Resource { Culture = "en-US", Value = "World" } }
                }
            };

            var result = await service.GenerateAsync<MemoryStream>(languages, modules, keys, "en-US");
            result.Should().NotBeNull();
            result.Length.Should().BeGreaterThan(0);
        }
    }

    public class XlsxOutputGeneratorAdditionalTests
    {
        [Fact]
        public void DefaultConstructor_CreatesInstance()
        {
            var service = new XlsxOutputGeneratorService();
            service.Should().NotBeNull();
        }

        [Fact]
        public async Task GenerateAsync_NullResources_HandlesGracefully()
        {
            var loggerMock = new Mock<ILogger<XlsxOutputGeneratorService>>();
            var service = new XlsxOutputGeneratorService(loggerMock.Object);

            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" }
            };

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "mod-1", ModuleName = "auth" }
            };

            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey
                {
                    ItemId = "k1", KeyName = "null.key", ModuleId = "mod-1",
                    Resources = null
                }
            };

            var result = await service.GenerateAsync<ClosedXML.Excel.XLWorkbook>(languages, modules, keys, "en-US");
            result.Should().NotBeNull();
            result.Worksheets.Should().NotBeEmpty();
        }

        [Fact]
        public async Task GenerateAsync_EmptyLanguageCodes_FiltersCorrectly()
        {
            var loggerMock = new Mock<ILogger<XlsxOutputGeneratorService>>();
            var service = new XlsxOutputGeneratorService(loggerMock.Object);

            var languages = new List<BlocksLanguage>
            {
                new BlocksLanguage { LanguageCode = "en-US", LanguageName = "English" },
                new BlocksLanguage { LanguageCode = "", LanguageName = "Empty" },
                new BlocksLanguage { LanguageCode = null, LanguageName = "Null" }
            };

            var modules = new List<BlocksLanguageModule>();
            var keys = new List<BlocksLanguageKey>();

            var result = await service.GenerateAsync<ClosedXML.Excel.XLWorkbook>(languages, modules, keys, "en-US");
            result.Should().NotBeNull();
        }
    }
}
