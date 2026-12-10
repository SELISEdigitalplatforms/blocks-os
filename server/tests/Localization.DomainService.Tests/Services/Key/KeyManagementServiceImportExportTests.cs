using Localization.DomainService.Tests.Shared;
using Blocks.Genesis;
using ClosedXML.Excel;
using DomainService.Storage;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Shared.Utilities;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Moq;
using StorageDriver;
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests
{
    public sealed class KeyManagementServiceImportExportTests : IDisposable
    {
        private readonly Mock<IKeyRepository> _keyRepositoryMock;
        private readonly Mock<IKeyTimelineRepository> _keyTimelineRepositoryMock;
        private readonly Mock<ILanguageFileGenerationHistoryRepository> _lfgHistoryMock;
        private readonly Mock<IValidator<KeyModel>> _validatorMock;
        private readonly Mock<ILanguageManagementService> _languageServiceMock;
        private readonly Mock<IModuleManagementService> _moduleServiceMock;
        private readonly Mock<IMessageClient> _messageClientMock;
        private readonly Mock<IAssistantService> _assistantServiceMock;
        private readonly Mock<IStorageDriverService> _storageDriverServiceMock;
        private readonly Mock<IServiceProvider> _serviceProviderMock;
        private readonly StorageHelper _storageHelper;
        private readonly Mock<INotificationService> _notificationServiceMock;
        private readonly Mock<IGlossaryRepository> _glossaryRepositoryMock;
        private readonly Mock<ILogger<KeyManagementService>> _loggerMock = new();
        private readonly KeyManagementService _service;

        public KeyManagementServiceImportExportTests()
        {
            Localization.DomainService.Tests.Shared.TestBlocksContext.Set("proj");
            // LoggerMessage-generated logs check IsEnabled first; the log assertions need it on.
            _loggerMock.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            _keyRepositoryMock = new Mock<IKeyRepository>();
            _keyTimelineRepositoryMock = new Mock<IKeyTimelineRepository>();
            _lfgHistoryMock = new Mock<ILanguageFileGenerationHistoryRepository>();
            _validatorMock = new Mock<IValidator<KeyModel>>();
            _languageServiceMock = new Mock<ILanguageManagementService>();
            _moduleServiceMock = new Mock<IModuleManagementService>();
            _messageClientMock = new Mock<IMessageClient>();
            _assistantServiceMock = new Mock<IAssistantService>();
            _storageDriverServiceMock = new Mock<IStorageDriverService>();
            _serviceProviderMock = new Mock<IServiceProvider>();
            var storageLoggerMock = new Mock<ILogger<StorageHelper>>();
            _storageHelper = new StorageHelper(storageLoggerMock.Object, _storageDriverServiceMock.Object);
            _notificationServiceMock = new Mock<INotificationService>();
            _glossaryRepositoryMock = new Mock<IGlossaryRepository>();

            _service = new KeyManagementService(
                _keyRepositoryMock.Object,
                _keyTimelineRepositoryMock.Object,
                _lfgHistoryMock.Object,
                _validatorMock.Object,
                _loggerMock.Object,
                _languageServiceMock.Object,
                _moduleServiceMock.Object,
                _messageClientMock.Object,
                _assistantServiceMock.Object,
                _storageDriverServiceMock.Object,
                _storageHelper,
                _serviceProviderMock.Object,
                _notificationServiceMock.Object,
                _glossaryRepositoryMock.Object
            );
        }

        private static MethodInfo GetInstanceMethod(string name)
            => typeof(KeyManagementService).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!;

        private Task<bool> InvokeImport(string methodName, Stream stream, FileResponse fileData)
            => (Task<bool>)GetInstanceMethod(methodName).Invoke(_service, new object[] { stream, fileData })!;

        private static FileResponse File(string name)
            => new FileResponse { Name = name, ItemId = "file-1", Url = "https://example.test/file" };

        private static MemoryStream BuildXlsx(bool includeKeyNameColumn = true, bool includeRows = true)
        {
            using var workbook = new XLWorkbook();
            var ws = workbook.AddWorksheet("Sheet1");
            ws.Cell(1, 1).Value = "ItemId";
            ws.Cell(1, 2).Value = "ModuleId";
            ws.Cell(1, 3).Value = "Module";
            ws.Cell(1, 4).Value = includeKeyNameColumn ? "KeyName" : "NotKeyName";
            ws.Cell(1, 5).Value = "en-US";
            ws.Cell(1, 6).Value = "de-DE";

            if (includeRows)
            {
                ws.Cell(2, 1).Value = "existing-id";
                ws.Cell(2, 2).Value = "module-1";
                ws.Cell(2, 3).Value = "auth";
                ws.Cell(2, 4).Value = "welcome";
                ws.Cell(2, 5).Value = "Welcome";
                ws.Cell(2, 6).Value = "Willkommen";
            }

            var ms = new MemoryStream();
            workbook.SaveAs(ms);
            ms.Position = 0;
            return ms;
        }

        // ---- TranslateBlocksLanguageKeys (public) ----

        [Fact]
        public async Task TranslateBlocksLanguageKeys_WithMissingResources_TranslatesAndUpdates()
        {
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ReturnsAsync(new List<Language>
                {
                    new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = true },
                    new() { LanguageCode = "de-DE", LanguageName = "German" }
                });

            var resourceKey = new BlocksLanguageKey
            {
                ItemId = "key-1",
                KeyName = "welcome",
                ModuleId = "module-1",
                Resources = new[]
                {
                    new Resource { Culture = "en-US", Value = "Welcome" },
                    new Resource { Culture = "de-DE", Value = "" }
                }
            };

            // Bulk translate reads its keys with one query (#347 H11).
            _keyRepositoryMock.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync(new List<BlocksLanguageKey> { resourceKey });
            _assistantServiceMock.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()))
                .ReturnsAsync(new SuggestionResult { Content = "Willkommen" });
            _keyRepositoryMock.SetupTranslatedWrites();

            var request = new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "corr-1",
                DefaultLanguage = "en-US",
                KeyIds = new List<string> { "key-1" },
                OperationId = "op-1"
            };

            var result = await _service.TranslateBlocksLanguageKeys(request);

            result.Succeeded.Should().BeTrue();
            _assistantServiceMock.Verify(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.AtLeastOnce);
            _keyRepositoryMock.Verify(r => r.UpdateTranslatedKeysAsync(It.IsAny<IReadOnlyList<TranslatedKeyWrite>>()), Times.Once);
        }

        [Fact]
        public async Task TranslateBlocksLanguageKeys_KeyNotFound_SkipsWithoutUpdate()
        {
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = true } });
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKey(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync((BlocksLanguageKey?)null);

            var request = new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "corr-1",
                DefaultLanguage = "en-US",
                KeyIds = new List<string> { "missing" },
                OperationId = "op-1"
            };

            var result = await _service.TranslateBlocksLanguageKeys(request);

            result.Succeeded.Should().BeTrue();
            _keyRepositoryMock.Verify(r => r.UpdateTranslatedKeysAsync(It.IsAny<IReadOnlyList<TranslatedKeyWrite>>()), Times.Never);
        }

        [Fact]
        public async Task TranslateBlocksLanguageKeys_WhenRepositoryThrows_ReturnsFalse()
        {
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ThrowsAsync(new InvalidOperationException("boom"));

            var request = new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "corr-1",
                DefaultLanguage = "en-US",
                KeyIds = new List<string> { "key-1" },
                OperationId = "op-1"
            };

            var result = await _service.TranslateBlocksLanguageKeys(request);

            result.Succeeded.Should().BeFalse();
        }

        // ---- ImportExcelFile / ProcessExcelCells (private) ----

        [Fact]
        public async Task ImportExcelFile_NewKey_InsertsAndReturnsTrue()
        {
            _moduleServiceMock.Setup(m => m.GetModulesAsync())
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKey(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync((BlocksLanguageKey?)null);

            using var stream = BuildXlsx();
            var result = await InvokeImport("ImportExcelFile", stream, File("uilm.xlsx"));

            result.Should().BeTrue();
            _keyRepositoryMock.Verify(r => r.InsertOrMergeResourceKeysAsync(
                It.Is<List<BlocksLanguageKey>>(k => k.Any(x => x.KeyName == "welcome"))), Times.Once);
        }

        [Fact]
        public async Task ImportExcelFile_ExistingKey_UpdatesAndReturnsTrue()
        {
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>
                {
                    new() { ItemId = "module-1", ModuleName = "auth" }
                });
            // SPEC20: the stored keys of a file are read in one batch.
            _keyRepositoryMock.Setup(r => r.GetKeysForImportAsync(It.IsAny<IReadOnlyCollection<(string ModuleId, string KeyName)>>()))
                .ReturnsAsync(new List<BlocksLanguageKey> { new() { ItemId = "existing-id", KeyName = "welcome", ModuleId = "module-1" } });
            // #304: only a changed key is written (the stored key has no value yet), in chunks through the import's own update.
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = true } });
            _keyRepositoryMock.Setup(r => r.UpdateImportedKeysAsync(It.IsAny<IReadOnlyCollection<BlocksLanguageKey>>()))
                .ReturnsAsync(1L);

            using var stream = BuildXlsx();
            var result = await InvokeImport("ImportExcelFile", stream, File("uilm.xlsx"));

            result.Should().BeTrue();
            _keyRepositoryMock.Verify(r => r.UpdateImportedKeysAsync(
                It.Is<IReadOnlyCollection<BlocksLanguageKey>>(k => k.Any(x => x.ItemId == "existing-id"))), Times.Once);
        }

        [Fact]
        public async Task ImportExcelFile_MissingRequiredColumn_ReturnsFalse()
        {
            using var stream = BuildXlsx(includeKeyNameColumn: false);
            var result = await InvokeImport("ImportExcelFile", stream, File("uilm.xlsx"));

            result.Should().BeFalse();
            _keyRepositoryMock.Verify(r => r.InsertOrMergeResourceKeysAsync(It.IsAny<List<BlocksLanguageKey>>()), Times.Never);
        }

        [Fact]
        public async Task ImportExcelFile_CorruptStream_ReturnsFalse()
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("this is not a workbook"));
            var result = await InvokeImport("ImportExcelFile", stream, File("uilm.xlsx"));

            result.Should().BeFalse();
            VerifyNoWrites();
        }

        // ---- ImportCsvFile / ImportJsonFile (private) ----

        [Fact]
        public async Task ImportCsvFile_ValidCsv_ImportsAndReturnsTrue()
        {
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKey(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync((BlocksLanguageKey?)null);

            var csv = "ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength,de-DE,de-DE_CharacterLength\n" +
                      "1,m1,auth,hello,Hello,5,Hallo,5\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            var result = await InvokeImport("ImportCsvFile", stream, File("uilm.csv"));

            result.Should().BeTrue();
            _keyRepositoryMock.Verify(r => r.InsertOrMergeResourceKeysAsync(
                It.Is<List<BlocksLanguageKey>>(k => k.Any(x => x.KeyName == "hello"))), Times.Once);
        }

        [Fact]
        public async Task ImportCsvFile_CorruptStream_ReturnsFalse()
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(""));
            var result = await InvokeImport("ImportCsvFile", stream, File("uilm.csv"));
            result.Should().BeFalse();
            VerifyNoWrites();
        }

        [Fact]
        public async Task ImportJsonFile_ValidJson_ImportsAndReturnsTrue()
        {
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKey(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync((BlocksLanguageKey?)null);

            var json = "[{\"_id\":\"1\",\"Module\":\"auth\",\"ModuleId\":\"m1\",\"KeyName\":\"hello\"," +
                       "\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Hello\"}]}]";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

            var result = await InvokeImport("ImportJsonFile", stream, File("uilm.json"));

            result.Should().BeTrue();
            _keyRepositoryMock.Verify(r => r.InsertOrMergeResourceKeysAsync(
                It.Is<List<BlocksLanguageKey>>(k => k.Any(x => x.KeyName == "hello"))), Times.Once);
        }

        [Fact]
        public async Task ImportJsonFile_CorruptStream_ReturnsFalse()
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("{ not json"));
            var result = await InvokeImport("ImportJsonFile", stream, File("uilm.json"));
            result.Should().BeFalse();
            VerifyNoWrites();
        }

        // ---- ImportXlfFile (private) ----

        private const string BaseXlf = @"<?xml version=""1.0"" encoding=""utf-8""?>
<xliff version=""1.2"" xmlns=""urn:oasis:names:tc:xliff:document:1.2"">
  <file source-language=""en"" original=""auth"">
    <body>
      <trans-unit id=""1"">
        <source>Hello</source>
      </trans-unit>
    </body>
  </file>
</xliff>";

        [Fact]
        public async Task ImportXlfFile_ValidBaseFile_ImportsAndReturnsTrue()
        {
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English" } });
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKeys(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync(new List<BlocksLanguageKey>());
            _keyRepositoryMock.Setup(r => r.UpsertResourceKeysWithMergeAsync(
                    It.IsAny<IEnumerable<BlocksLanguageKey>>(), It.IsAny<string?>()))
                .ReturnsAsync((1L, 0L));

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(BaseXlf));
            var result = await InvokeImport("ImportXlfFile", stream, File("messages.xlf"));

            result.Should().BeTrue();
            _keyRepositoryMock.Verify(r => r.UpsertResourceKeysWithMergeAsync(
                It.IsAny<IEnumerable<BlocksLanguageKey>>(), It.IsAny<string?>()), Times.Once);
        }

        [Fact]
        public async Task ImportXlfFile_InvalidFileName_ReturnsFalse()
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(BaseXlf));
            var result = await InvokeImport("ImportXlfFile", stream, File("random.xlf"));

            result.Should().BeFalse();
            _keyRepositoryMock.Verify(r => r.UpsertResourceKeysWithMergeAsync(
                It.IsAny<IEnumerable<BlocksLanguageKey>>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task ImportXlfFile_UnmappedLanguage_ReturnsFalse()
        {
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English" } });

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(BaseXlf));
            var result = await InvokeImport("ImportXlfFile", stream, File("messages.zz.xlf"));

            result.Should().BeFalse();
        }

        // ---- Import write order: modules before keys, key counts last ----

        private List<string> RecordImportWriteOrder()
        {
            var calls = new List<string>();
            _keyRepositoryMock.Setup(r => r.InsertModulesSkippingTakenNamesAsync(It.IsAny<List<BlocksLanguageModule>>()))
                .Callback(() => calls.Add("modules"))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.InsertOrMergeResourceKeysAsync(It.IsAny<List<BlocksLanguageKey>>()))
                .Callback(() => calls.Add("keys"))
                .ReturnsAsync(new List<BlocksLanguageKey>());
            _keyRepositoryMock.Setup(r => r.UpsertResourceKeysWithMergeAsync(It.IsAny<IEnumerable<BlocksLanguageKey>>(), It.IsAny<string?>()))
                .Callback(() => calls.Add("keys"))
                .ReturnsAsync((1L, 0L));
            _keyRepositoryMock.Setup(r => r.UpdateKeysCountOfAppAsync(
                    It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback(() => calls.Add("counts"))
                .ReturnsAsync(true);
            // #304: the JSON, CSV and XLSX import recounts its modules in one call.
            _keyRepositoryMock.Setup(r => r.UpdateKeysCountOfAppsAsync(
                    It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback(() => calls.Add("counts"))
                .Returns(Task.CompletedTask);
            return calls;
        }

        [Fact]
        public async Task ImportCsvFile_NewModule_SavesModuleBeforeKeysAndCountsLast()
        {
            var calls = RecordImportWriteOrder();
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKey(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync((BlocksLanguageKey?)null);

            var csv = "ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength\n" +
                      "1,m1,auth,hello,Hello,5\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            var result = await InvokeImport("ImportCsvFile", stream, File("uilm.csv"));

            result.Should().BeTrue();
            calls.Should().Equal("modules", "keys", "counts");
        }

        [Fact]
        public async Task ImportExcelFile_NewModule_SavesModuleBeforeKeysAndCountsLast()
        {
            var calls = RecordImportWriteOrder();
            _moduleServiceMock.Setup(m => m.GetModulesAsync())
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKey(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync((BlocksLanguageKey?)null);

            using var stream = BuildXlsx();
            var result = await InvokeImport("ImportExcelFile", stream, File("uilm.xlsx"));

            result.Should().BeTrue();
            calls.Should().Equal("modules", "keys", "counts");
        }

        [Fact]
        public async Task ImportXlfFile_NewModule_SavesModuleBeforeKeysAndCountsLast()
        {
            var calls = RecordImportWriteOrder();
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English" } });
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKeys(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync(new List<BlocksLanguageKey>());

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(BaseXlf));
            var result = await InvokeImport("ImportXlfFile", stream, File("messages.xlf"));

            result.Should().BeTrue();
            calls.Should().Equal("modules", "keys", "counts");
        }

        // ---- ImportUilmFile (public dispatch) ----

        [Fact]
        public async Task ImportUilmFile_FileNotFound_ReturnsFalse()
        {
            _storageDriverServiceMock.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((FileResponse?)null);

            var result = await _service.ImportUilmFile(new UilmImportEvent
            {
                FileId = "missing",
                ProjectKey = "proj"
            });

            result.Should().BeFalse();
        }

        // ---- SPEC7: import parsing and failure reporting ----

        private StubHandler? _download;

        public void Dispose() => _download?.Dispose();

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly HttpStatusCode _status;
            private readonly byte[] _content;
            public List<HttpRequestMessage> Requests { get; } = new();

            public StubHandler(HttpStatusCode status, byte[] content)
            {
                _status = status;
                _content = content;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request);
                return Task.FromResult(new HttpResponseMessage(_status) { Content = new ByteArrayContent(_content) });
            }
        }

        /// <summary>Serves <paramref name="content"/> as the stored file <paramref name="name"/> through a stubbed IHttpClientFactory.</summary>
        private void ArrangeDownload(string name, byte[] content, HttpStatusCode status = HttpStatusCode.OK)
        {
            _storageDriverServiceMock.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync(new FileResponse { Name = name, ItemId = "file-1", Url = "https://storage.test/file-1" });
            _download?.Dispose();
            var handler = _download = new StubHandler(status, content);
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
            _serviceProviderMock.Setup(s => s.GetService(typeof(IHttpClientFactory))).Returns(factory.Object);
        }

        private void ArrangeDownload(string name, string content, HttpStatusCode status = HttpStatusCode.OK)
            => ArrangeDownload(name, Encoding.UTF8.GetBytes(content), status);

        private static UilmImportEvent ImportRequest() => new() { FileId = "file-1", ProjectKey = "proj" };

        /// <summary>An empty tenant: no modules, no keys; every write succeeds.</summary>
        private void ArrangeEmptyTenant()
        {
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _moduleServiceMock.Setup(m => m.GetModulesAsync()).ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKey(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync((BlocksLanguageKey?)null);
            _keyRepositoryMock.Setup(r => r.GetUilmResourceKeys(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(),
                    It.IsAny<string>()))
                .ReturnsAsync(new List<BlocksLanguageKey>());
            _keyRepositoryMock.Setup(r => r.InsertModulesSkippingTakenNamesAsync(It.IsAny<List<BlocksLanguageModule>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.UpsertResourceKeysWithMergeAsync(It.IsAny<IEnumerable<BlocksLanguageKey>>(), It.IsAny<string?>()))
                .ReturnsAsync((1L, 0L));
            _languageServiceMock.Setup(s => s.GetLanguagesAsync())
                .ReturnsAsync(new List<Language>
                {
                    new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = true },
                    new() { LanguageCode = "de-DE", LanguageName = "German" },
                    // SPEC20: only the project's languages are imported.
                    new() { LanguageCode = "fr-FR", LanguageName = "French" }
                });
        }

        /// <summary>Captures the new keys the import writes.</summary>
        private List<BlocksLanguageKey> CaptureInsertedKeys()
        {
            var inserted = new List<BlocksLanguageKey>();
            _keyRepositoryMock.Setup(r => r.InsertOrMergeResourceKeysAsync(It.IsAny<List<BlocksLanguageKey>>()))
                .Callback<List<BlocksLanguageKey>>(keys => inserted.AddRange(keys))
                .ReturnsAsync(new List<BlocksLanguageKey>());
            return inserted;
        }

        private void VerifyNoWrites()
        {
            _keyRepositoryMock.Verify(r => r.InsertModulesSkippingTakenNamesAsync(It.IsAny<List<BlocksLanguageModule>>()), Times.Never);
            _keyRepositoryMock.Verify(r => r.InsertUilmApplications(It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<string>()), Times.Never);
            _keyRepositoryMock.Verify(r => r.UpdateBulkUilmApplications(It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never);
            _keyRepositoryMock.Verify(r => r.UpdateUilmResourceKeysForChangeAll(It.IsAny<List<BlocksLanguageKey>>()), Times.Never);
            _keyRepositoryMock.Verify(r => r.InsertOrMergeResourceKeysAsync(It.IsAny<List<BlocksLanguageKey>>()), Times.Never);
            _keyRepositoryMock.Verify(r => r.UpsertResourceKeysWithMergeAsync(It.IsAny<IEnumerable<BlocksLanguageKey>>(), It.IsAny<string?>()), Times.Never);
            _keyRepositoryMock.Verify(r => r.UpdateKeysCountOfAppAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        private List<(LogLevel Level, string Message, Exception? Exception)> Logs() =>
            _loggerMock.Invocations
                .Where(i => i.Method.Name == nameof(ILogger.Log))
                .Select(i => ((LogLevel)i.Arguments[0], i.Arguments[2]?.ToString() ?? "", i.Arguments[3] as Exception))
                .ToList();

        private static string LanguageXlf => @"<?xml version=""1.0"" encoding=""utf-8""?>
<xliff version=""1.2"" xmlns=""urn:oasis:names:tc:xliff:document:1.2"">
  <file source-language=""en"" target-language=""de"" original=""auth"">
    <body>
      <trans-unit id=""1"">
        <source>Hello</source>
        <target>Hallo</target>
      </trans-unit>
    </body>
  </file>
</xliff>";

        [Theory]
        [InlineData("Keys.XLSX")]
        [InlineData("keys.Xlsx")]
        public async Task Spec7_H8_an_upper_case_xlsx_extension_is_imported_by_the_excel_parser(string name)
        {
            ArrangeEmptyTenant();
            var inserted = CaptureInsertedKeys();
            ArrangeDownload(name, BuildXlsx().ToArray());

            var result = await _service.ImportUilmFile(ImportRequest());

            result.Should().BeTrue();
            inserted.Should().ContainSingle().Which.KeyName.Should().Be("welcome");
            // SPEC20: every format goes through one analyzer, which reads the modules from the key repository.
            _keyRepositoryMock.Verify(r => r.GetUilmApplications<BlocksLanguageModule>(
                It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()), Times.Once);
        }

        [Fact]
        public async Task Spec7_H8_an_upper_case_json_extension_is_imported_by_the_json_parser()
        {
            ArrangeEmptyTenant();
            var inserted = CaptureInsertedKeys();
            ArrangeDownload("uilm.Json", "[{\"_id\":\"1\",\"Module\":\"auth\",\"ModuleId\":\"m1\",\"KeyName\":\"hello\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Hello\"}]}]");

            (await _service.ImportUilmFile(ImportRequest())).Should().BeTrue();

            inserted.Should().ContainSingle().Which.KeyName.Should().Be("hello");
        }

        [Fact]
        public async Task Spec7_H8_an_upper_case_csv_extension_is_imported_by_the_csv_parser()
        {
            ArrangeEmptyTenant();
            var inserted = CaptureInsertedKeys();
            ArrangeDownload("UILM.CSV", "ItemId,ModuleId,Module,KeyName,en-US\n1,m1,auth,hello,Hello\n");

            (await _service.ImportUilmFile(ImportRequest())).Should().BeTrue();

            inserted.Should().ContainSingle().Which.KeyName.Should().Be("hello");
        }

        [Fact]
        public async Task Spec7_H8_an_upper_case_xlf_extension_is_imported_by_the_xlf_parser()
        {
            ArrangeEmptyTenant();
            IEnumerable<BlocksLanguageKey>? upserted = null;
            _keyRepositoryMock.Setup(r => r.UpsertResourceKeysWithMergeAsync(It.IsAny<IEnumerable<BlocksLanguageKey>>(), It.IsAny<string?>()))
                .Callback<IEnumerable<BlocksLanguageKey>, string?>((keys, _) => upserted = keys.ToList())
                .ReturnsAsync((1L, 0L));
            ArrangeDownload("messages.de.XLF", LanguageXlf);

            (await _service.ImportUilmFile(ImportRequest())).Should().BeTrue();

            var key = upserted.Should().ContainSingle().Subject;
            key.KeyName.Should().Be("Hello");
            key.Resources.Should().Contain(r => r.Culture == "de-DE" && r.Value == "Hallo");
        }

        [Fact]
        public async Task Spec7_C7_an_unsupported_extension_returns_false_with_a_warning_and_writes_nothing()
        {
            ArrangeEmptyTenant();
            ArrangeDownload("keys.txt", "ItemId,ModuleId,Module,KeyName\n");

            var result = await _service.ImportUilmFile(ImportRequest());

            result.Should().BeFalse();
            Logs().Should().ContainSingle(l => l.Level == LogLevel.Warning)
                .Which.Message.Should().Be("ImportUilmFile: unsupported file type .txt for FileId file-1");
            VerifyNoWrites();
        }

        [Fact]
        public async Task Spec7_C7_a_file_without_an_extension_returns_false_with_a_warning()
        {
            ArrangeEmptyTenant();
            ArrangeDownload("keys", "x");

            (await _service.ImportUilmFile(ImportRequest())).Should().BeFalse();

            Logs().Should().Contain(l => l.Level == LogLevel.Warning && l.Message.Contains("unsupported file type"));
            VerifyNoWrites();
        }

        [Fact]
        public async Task Spec7_C8_a_404_download_returns_false_with_the_status_logged_and_writes_nothing()
        {
            ArrangeEmptyTenant();
            ArrangeDownload("uilm.csv", "not found", HttpStatusCode.NotFound);

            var act = () => _service.ImportUilmFile(ImportRequest());

            (await act.Should().NotThrowAsync()).Which.Should().BeFalse();
            Logs().Should().Contain(l => l.Level == LogLevel.Error && l.Message.Contains("404") && l.Message.Contains("file-1"));
            Logs().Should().NotContain(l => l.Exception is NullReferenceException);
            VerifyNoWrites();
            _download!.Requests.Should().ContainSingle().Which.Headers.GetValues("X-Blocks-Key").Should().Equal("proj");
        }

        [Fact]
        public async Task Spec7_C8_a_404_reference_file_fails_the_xlf_export()
        {
            _keyRepositoryMock.Setup(r => r.GetLanguageSettingAsync(It.IsAny<string>()))
                .ReturnsAsync(new BlocksLanguage { LanguageCode = "en-US", IsDefault = true });
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetAllLanguagesAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<BlocksLanguage> { new() { LanguageCode = "en-US", IsDefault = true }, new() { LanguageCode = "de-DE" } });
            ArrangeDownload("messages.xlf", "gone", HttpStatusCode.NotFound);

            var result = await _service.RunUilmExportAsync(new UilmExportEvent
            {
                FileId = "export-1", ProjectKey = "proj", OutputType = OutputType.Xlf, ReferenceFileId = "file-1", Languages = new List<string> { "de-DE" }
            });

            result.Status.Should().Be(UilmExportStatus.Failed);
            result.ErrorCode.Should().Be(UilmExportErrorCodes.ReferenceFileNotFound);
            Logs().Should().Contain(l => l.Level == LogLevel.Error && l.Message.Contains("404"));
            _storageDriverServiceMock.Verify(s => s.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()), Times.Never);
        }

        [Fact]
        public async Task Spec7_H9_a_quoted_csv_header_is_read_without_quotes_and_its_character_length_is_parsed()
        {
            ArrangeEmptyTenant();
            var inserted = CaptureInsertedKeys();
            var csv = "\"ItemId\",\"ModuleId\",\"Module\",\"KeyName\",\"fr-FR\",\"fr-FR_CharacterLength\"\n" +
                      "\"1\",\"m1\",\"auth\",\"hello\",\"Bonjour, monde\",\"14\"\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            (await InvokeImport("ImportCsvFile", stream, File("uilm.csv"))).Should().BeTrue();

            var key = inserted.Should().ContainSingle().Subject;
            key.KeyName.Should().Be("hello");
            key.Resources.Should().ContainSingle().Which.Should().BeEquivalentTo(new Resource { Culture = "fr-FR", Value = "Bonjour, monde", CharacterLength = 14 });
        }

        [Fact]
        public async Task Spec7_H9_a_quoted_header_name_with_a_comma_does_not_shift_later_columns()
        {
            ArrangeEmptyTenant();
            var inserted = CaptureInsertedKeys();
            var csv = "ItemId,ModuleId,Module,KeyName,\"Notes, internal\",de-DE\n" +
                      "1,m1,auth,hello,ignored,Hallo\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            (await InvokeImport("ImportCsvFile", stream, File("uilm.csv"))).Should().BeTrue();

            inserted.Single().Resources.Should().Contain(r => r.Culture == "de-DE" && r.Value == "Hallo");
        }

        [Fact]
        public async Task Spec7_H9_a_trailing_space_in_a_culture_header_and_a_trailing_empty_column_import_correctly()
        {
            ArrangeEmptyTenant();
            var inserted = CaptureInsertedKeys();
            var csv = "ItemId,ModuleId,Module,KeyName,fr-FR ,fr-FR_CharacterLength,\n" +
                      "1,m1,auth,hello,Bonjour,7,\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            (await InvokeImport("ImportCsvFile", stream, File("uilm.csv"))).Should().BeTrue();

            inserted.Single().Resources.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new Resource { Culture = "fr-FR", Value = "Bonjour", CharacterLength = 7 });
        }

        [Fact]
        public async Task Spec7_H10_reordered_csv_columns_are_identified_by_name()
        {
            ArrangeEmptyTenant();
            var inserted = CaptureInsertedKeys();
            var csv = "de-DE,KeyName,de-DE_CharacterLength,Module,IsPartiallyTranslated,ModuleId,en-US,ItemId\n" +
                      "Hallo,hello,5,auth,true,m1,Hello,1\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            (await InvokeImport("ImportCsvFile", stream, File("uilm.csv"))).Should().BeTrue();

            var key = inserted.Should().ContainSingle().Subject;
            key.KeyName.Should().Be("hello");
            key.IsPartiallyTranslated.Should().BeTrue();
            key.Resources.Select(r => (r.Culture, r.Value, r.CharacterLength)).Should().BeEquivalentTo(new[]
            {
                ("de-DE", "Hallo", 5),
                ("en-US", "Hello", 0)
            });
            _keyRepositoryMock.Verify(r => r.InsertModulesSkippingTakenNamesAsync(
                It.Is<List<BlocksLanguageModule>>(m => m.Single().ModuleName == "auth")), Times.Once);
        }

        [Theory]
        [InlineData("ModuleId,Module,KeyName,en-US\nm1,auth,hello,Hello\n", "ItemId")]
        [InlineData("ItemId,ModuleId,Module,en-US\n1,m1,auth,Hello\n", "KeyName")]
        [InlineData("ItemId,Module,en-US\n1,auth,Hello\n", "ModuleId, KeyName")]
        public async Task Spec7_C9_a_csv_without_a_required_column_fails_before_any_write_and_logs_the_missing_names(string csv, string missing)
        {
            ArrangeEmptyTenant();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            (await InvokeImport("ImportCsvFile", stream, File("uilm.csv"))).Should().BeFalse();

            VerifyNoWrites();
            var error = Logs().Should().ContainSingle(l => l.Level == LogLevel.Error).Subject;
            error.Message.Should().Contain("Stage: Parse").And.Contain("nothing was written");
            error.Exception!.Message.Should().Contain(missing);
        }

        [Fact]
        public async Task Spec7_C10_an_xlf_that_cannot_be_parsed_writes_nothing()
        {
            ArrangeEmptyTenant();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<xliff><broken"));

            (await InvokeImport("ImportXlfFile", stream, File("messages.xlf"))).Should().BeFalse();

            VerifyNoWrites();
            Logs().Should().ContainSingle(l => l.Level == LogLevel.Error).Which.Message.Should().Contain("Stage: Parse");
        }

        [Fact]
        public async Task Spec7_C11_a_key_write_failure_after_the_module_insert_is_logged_as_partial_and_recounts_the_module()
        {
            ArrangeEmptyTenant();
            List<BlocksLanguageModule>? insertedModules = null;
            _keyRepositoryMock.Setup(r => r.InsertModulesSkippingTakenNamesAsync(It.IsAny<List<BlocksLanguageModule>>()))
                .Callback<List<BlocksLanguageModule>>(m => insertedModules = m.ToList())
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.InsertOrMergeResourceKeysAsync(It.IsAny<List<BlocksLanguageKey>>()))
                .ThrowsAsync(new MongoException("connection lost"));
            var csv = "ItemId,ModuleId,Module,KeyName,en-US\n1,,auth,hello,Hello\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

            var result = await InvokeImport("ImportCsvFile", stream, File("uilm.csv"));

            result.Should().BeFalse();
            var moduleId = insertedModules.Should().ContainSingle().Subject.ItemId;
            var error = Logs().Should().ContainSingle(l => l.Level == LogLevel.Error).Subject;
            error.Message.Should().Contain("file-1").And.Contain("uilm.csv").And.Contain("Stage: Write")
                .And.Contain("partially applied").And.Contain("re-importing the same file completes it");
            error.Exception.Should().BeOfType<MongoException>();
            _keyRepositoryMock.Verify(r => r.UpdateKeysCountOfAppsAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Contains(moduleId)), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task Spec7_C11_a_failing_recount_is_logged_and_the_import_still_returns_false()
        {
            ArrangeEmptyTenant();
            _keyRepositoryMock.Setup(r => r.InsertOrMergeResourceKeysAsync(It.IsAny<List<BlocksLanguageKey>>()))
                .ThrowsAsync(new MongoException("connection lost"));
            _keyRepositoryMock.Setup(r => r.UpdateKeysCountOfAppsAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new MongoException("still down"));
            var json = "[{\"_id\":\"1\",\"Module\":\"auth\",\"ModuleId\":\"m1\",\"KeyName\":\"hello\",\"Resources\":[]}]";
            var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

            var act = () => InvokeImport("ImportJsonFile", stream, File("uilm.json"));

            (await act.Should().NotThrowAsync()).Which.Should().BeFalse();
            Logs().Where(l => l.Level == LogLevel.Error).Should().HaveCount(2);
            Logs().Should().Contain(l => l.Message.Contains("Could not recompute the key count"));
        }

        [Fact]
        public async Task Spec7_C11_an_excel_key_write_failure_recounts_the_existing_module_it_updated()
        {
            ArrangeEmptyTenant();
            _moduleServiceMock.Setup(m => m.GetModulesAsync())
                .ReturnsAsync(new List<BlocksLanguageModule> { new() { ItemId = "module-1", ModuleName = "auth" } });
            _keyRepositoryMock.Setup(r => r.InsertOrMergeResourceKeysAsync(It.IsAny<List<BlocksLanguageKey>>()))
                .ThrowsAsync(new MongoException("connection lost"));

            (await InvokeImport("ImportExcelFile", BuildXlsx(), File("uilm.xlsx"))).Should().BeFalse();

            Logs().Should().ContainSingle(l => l.Level == LogLevel.Error).Which.Message.Should().Contain("Stage: Write");
            _keyRepositoryMock.Verify(r => r.UpdateKeysCountOfAppsAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Contains("module-1")), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        }

        // H11: files the console exports import with the same keys and values.

        private static readonly List<BlocksLanguage> ExportLanguages = new()
        {
            new() { LanguageCode = "en-US", IsDefault = true },
            new() { LanguageCode = "de-DE" }
        };

        private static readonly List<BlocksLanguageModule> ExportModules = new() { new() { ItemId = "module-1", ModuleName = "auth" } };

        private static List<BlocksLanguageKey> ExportKeys() => new()
        {
            new()
            {
                ItemId = "k1", ModuleId = "module-1", KeyName = "welcome",
                Resources = new[] { new Resource { Culture = "en-US", Value = "Welcome, friend" }, new Resource { Culture = "de-DE", Value = "Willkommen", CharacterLength = 10 } }
            },
            new()
            {
                ItemId = "k2", ModuleId = "module-1", KeyName = "bye \"now\"",
                Resources = new[] { new Resource { Culture = "en-US", Value = "Bye" }, new Resource { Culture = "de-DE", Value = "Tschüss", CharacterLength = 7 } }
            }
        };

        private void ArrangeExistingModule()
        {
            ArrangeEmptyTenant();
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                    It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(ExportModules.ToList());
            _moduleServiceMock.Setup(m => m.GetModulesAsync()).ReturnsAsync(ExportModules.ToList());
        }

        private static void ShouldMatchExport(List<BlocksLanguageKey> imported, bool characterLengths)
        {
            imported.Select(k => (k.ModuleId, k.KeyName)).Should().BeEquivalentTo(new[] { ("module-1", "welcome"), ("module-1", "bye \"now\"") });
            foreach (var source in ExportKeys())
            {
                var key = imported.Single(k => k.KeyName == source.KeyName);
                key.Resources.Select(r => (r.Culture, r.Value)).Should().BeEquivalentTo(source.Resources.Select(r => (r.Culture, r.Value)));
                if (characterLengths)
                {
                    key.Resources.Single(r => r.Culture == "de-DE").CharacterLength.Should().Be(source.Resources.Single(r => r.Culture == "de-DE").CharacterLength);
                }
            }
        }

        [Fact]
        public async Task Spec7_H11_an_exported_csv_imports_with_the_same_keys_and_values()
        {
            ArrangeExistingModule();
            var inserted = CaptureInsertedKeys();
            var csv = await new CsvOutputGeneratorService(NullLogger<CsvOutputGeneratorService>.Instance).GenerateAsync<MemoryStream>(ExportLanguages, ExportModules, ExportKeys(), "en-US");

            (await InvokeImport("ImportCsvFile", new MemoryStream(csv.ToArray()), File("export.csv"))).Should().BeTrue();

            ShouldMatchExport(inserted, characterLengths: true);
        }

        [Fact]
        public async Task Spec7_H11_an_exported_xlsx_imports_with_the_same_keys_and_values()
        {
            ArrangeExistingModule();
            var inserted = CaptureInsertedKeys();
            using var workbook = await new XlsxOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance).GenerateAsync<XLWorkbook>(ExportLanguages, ExportModules, ExportKeys(), "en-US");
            var stream = new MemoryStream();
            workbook.SaveAs(stream);
            stream.Position = 0;

            (await InvokeImport("ImportExcelFile", stream, File("export.xlsx"))).Should().BeTrue();

            ShouldMatchExport(inserted, characterLengths: false);
        }

        [Fact]
        public async Task Spec7_H11_an_exported_json_imports_with_the_same_keys_and_values()
        {
            ArrangeExistingModule();
            var inserted = CaptureInsertedKeys();
            var json = await new JsonOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance).GenerateAsync<string>(ExportLanguages, ExportModules, ExportKeys(), "en-US");

            (await InvokeImport("ImportJsonFile", new MemoryStream(Encoding.UTF8.GetBytes(json)), File("export.json"))).Should().BeTrue();

            ShouldMatchExport(inserted, characterLengths: true);
        }

        // ---- SPEC23 H9, C17: the fixed exports still import unchanged ----

        private static List<BlocksLanguageKey> PartiallyTranslatedExportKeys()
        {
            var keys = ExportKeys();
            keys[0].IsPartiallyTranslated = true;
            keys.Add(new BlocksLanguageKey { ItemId = "k3", ModuleId = "module-1", KeyName = "empty", Resources = null });
            return keys;
        }

        // The export writes the lengths (UilmExportGeneratorTests); today's Excel importer ignores <culture>_CharacterLength
        // columns. SPEC20's import (UilmImportAnalyzer) reads them; SPEC23 H9 relies on it, so this is enabled once SPEC20 is merged.
        [Fact(Skip = "Needs SPEC20's import, which reads <culture>_CharacterLength from XLSX; enable after SPEC20 merges into dev.")]
        public async Task Spec23_H9_an_exported_xlsx_imports_with_its_character_lengths()
        {
            ArrangeExistingModule();
            var inserted = CaptureInsertedKeys();
            using var workbook = await new XlsxOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance).GenerateAsync<XLWorkbook>(ExportLanguages, ExportModules, ExportKeys(), "en-US");
            var stream = new MemoryStream();
            workbook.SaveAs(stream);
            stream.Position = 0;

            (await InvokeImport("ImportExcelFile", stream, File("export.xlsx"))).Should().BeTrue();

            ShouldMatchExport(inserted, characterLengths: true);
        }

        [Fact]
        public async Task Spec23_C5_C17_an_exported_csv_with_a_bom_and_a_key_without_values_imports()
        {
            ArrangeExistingModule();
            var inserted = CaptureInsertedKeys();
            using var csv = await new CsvOutputGeneratorService(NullLogger<CsvOutputGeneratorService>.Instance).GenerateAsync<MemoryStream>(ExportLanguages, ExportModules, PartiallyTranslatedExportKeys(), "en-US");
            var bytes = csv.ToArray();
            bytes.Take(3).Should().Equal(new byte[] { 0xEF, 0xBB, 0xBF });

            (await InvokeImport("ImportCsvFile", new MemoryStream(bytes), File("export.csv"))).Should().BeTrue();

            inserted.Where(k => k.KeyName != "empty").Should().HaveCount(2);
            ShouldMatchExport(inserted.Where(k => k.KeyName != "empty").ToList(), characterLengths: true);
        }

        [Fact]
        public async Task Spec23_C17_a_csv_exported_before_the_bom_still_imports()
        {
            ArrangeExistingModule();
            var inserted = CaptureInsertedKeys();
            using var csv = await new CsvOutputGeneratorService(NullLogger<CsvOutputGeneratorService>.Instance).GenerateAsync<MemoryStream>(ExportLanguages, ExportModules, ExportKeys(), "en-US");
            var withoutBom = csv.ToArray().Skip(3).ToArray();

            (await InvokeImport("ImportCsvFile", new MemoryStream(withoutBom), File("export.csv"))).Should().BeTrue();

            ShouldMatchExport(inserted, characterLengths: true);
        }

        [Fact]
        public async Task Spec23_H9_an_exported_json_keeps_partially_translated_and_imports()
        {
            ArrangeExistingModule();
            var inserted = CaptureInsertedKeys();
            var json = await new JsonOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance).GenerateAsync<string>(ExportLanguages, ExportModules, PartiallyTranslatedExportKeys(), "en-US");

            (await InvokeImport("ImportJsonFile", new MemoryStream(Encoding.UTF8.GetBytes(json)), File("export.json"))).Should().BeTrue();

            ShouldMatchExport(inserted.Where(k => k.KeyName != "empty").ToList(), characterLengths: true);
            inserted.Single(k => k.KeyName == "welcome").IsPartiallyTranslated.Should().BeTrue();
        }

        // ---- GetLanguageStreamMapFromTemplate (private) ----

        [Fact]
        public async Task GetLanguageStreamMapFromTemplate_ProducesOneStreamPerLanguage()
        {
            var template = @"<?xml version=""1.0"" encoding=""utf-8""?>
<xliff version=""1.2"" xmlns=""urn:oasis:names:tc:xliff:document:1.2"">
  <file source-language=""en"" original=""auth"">
    <body>
      <trans-unit id=""1"">
        <source>Hello</source>
        <target>Hello</target>
      </trans-unit>
    </body>
  </file>
</xliff>";
            using var referenceStream = new MemoryStream(Encoding.UTF8.GetBytes(template));
            var resourceKeys = new List<BlocksLanguageKey>
            {
                new()
                {
                    KeyName = "Hello",
                    Resources = new[]
                    {
                        new Resource { Culture = "de-DE", Value = "Hallo" },
                        new Resource { Culture = "fr-FR", Value = "Bonjour" }
                    }
                }
            };
            var languages = new List<string> { "de-DE", "fr-FR" };

            var method = GetInstanceMethod("GetLanguageStreamMapFromTemplate");
            var task = (Task<Dictionary<string, MemoryStream>>)method.Invoke(
                _service, new object[] { languages, referenceStream, resourceKeys })!;
            var map = await task;

            map.Should().ContainKey("messages.de.xlf");
            map.Should().ContainKey("messages.fr.xlf");
            map["messages.de.xlf"].Length.Should().BeGreaterThan(0);
        }

        // ---- ExportUilmFile: default language (SPEC2 C10, H10) ----

        [Theory]
        [InlineData(OutputType.Xlsx)]
        [InlineData(OutputType.Json)]
        [InlineData(OutputType.Csv)]
        [InlineData(OutputType.Xlf)]
        public async Task RunUilmExportAsync_TenantWithoutDefaultLanguage_FailsBeforeReadingKeys(OutputType outputType)
        {
            _keyRepositoryMock.Setup(r => r.GetLanguageSettingAsync(It.IsAny<string>())).ReturnsAsync((BlocksLanguage)null!);
            var request = new UilmExportEvent { FileId = "file-1", ProjectKey = "proj", OutputType = outputType };

            var act = () => _service.RunUilmExportAsync(request);

            var outcome = (await act.Should().NotThrowAsync()).Which;
            outcome.Status.Should().Be(UilmExportStatus.Failed);
            outcome.ErrorCode.Should().Be(UilmExportErrorCodes.NoDefaultLanguage);
            outcome.Unexpected.Should().BeNull();
            _keyRepositoryMock.Verify(r => r.GetUilmApplications<BlocksLanguageModule>(
                It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()), Times.Never);
            _keyRepositoryMock.Verify(r => r.GetUilmResourceKeysForExportAsync(
                It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()), Times.Never);
        }

        [Fact]
        public async Task ExportUilmFile_WithDefaultLanguage_GeneratesWithItsCode()
        {
            _keyRepositoryMock.Setup(r => r.GetLanguageSettingAsync(It.IsAny<string>()))
                .ReturnsAsync(new BlocksLanguage { LanguageCode = "de-DE", IsDefault = true });
            _keyRepositoryMock.Setup(r => r.GetUilmApplications<BlocksLanguageModule>(
                It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageModule, bool>>>()))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _keyRepositoryMock.Setup(r => r.GetAllLanguagesAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<BlocksLanguage> { new() { LanguageCode = "de-DE" } });
            var jsonGen = new Mock<JsonOutputGeneratorService>();
            _serviceProviderMock.Setup(s => s.GetService(typeof(JsonOutputGeneratorService))).Returns(jsonGen.Object);
            string? defaultCode = null;
            jsonGen.Setup(x => x.GenerateAsync<MemoryStream>(It.IsAny<List<BlocksLanguage>>(), It.IsAny<List<BlocksLanguageModule>>(),
                    It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<string>()))
                .Callback<List<BlocksLanguage>, List<BlocksLanguageModule>, List<BlocksLanguageKey>, string>((_, _, _, code) => defaultCode = code)
                .ReturnsAsync((MemoryStream?)null);

            await _service.RunUilmExportAsync(new UilmExportEvent { FileId = "file-1", ProjectKey = "proj", OutputType = OutputType.Json });

            defaultCode.Should().Be("de-DE");
        }
    }

    /// <summary>Forwards every call to the real repository, except that the first new-key insert fails (SPEC7 C12).</summary>
#pragma warning disable CA1812, CA1852 // created by DispatchProxy.Create, which derives from it.
    internal class FailFirstKeyInsertProxy : DispatchProxy
    {
        public IKeyRepository Target { get; set; } = null!;
        public bool Failed { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (!Failed && targetMethod.Name == nameof(IKeyRepository.InsertOrMergeResourceKeysAsync))
            {
                Failed = true;
                throw new MongoException("connection lost while inserting keys");
            }

            try
            {
                return targetMethod.Invoke(Target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw ex.InnerException;
            }
        }
    }
#pragma warning restore CA1812, CA1852

    /// <summary>
    /// SPEC7 C12 against real MongoDB (EphemeralMongo, or BLOCKS_TEST_MONGO_URI): an import that failed while writing keys
    /// ends, after the same file is imported again, with one row per ModuleId + KeyName holding the file's values.
    /// </summary>
    public sealed class KeyManagementServiceImportConvergenceMongoTests : IDisposable
    {
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_spec7_" + Guid.NewGuid().ToString("N");
        private readonly string _tenantId = "spec7-tenant-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<BlocksLanguageKey> _keys;
        private readonly IMongoCollection<BlocksLanguageModule> _modules;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly LocalizationUniquenessRepository _uniqueness;

        public KeyManagementServiceImportConvergenceMongoTests()
        {
            TestBlocksContext.Set(_tenantId);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _database = _client.GetDatabase(_databaseName);
            _database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _keys = _database.GetCollection<BlocksLanguageKey>(LocalizationUniquenessRepository.KeyCollectionName);
            _modules = _database.GetCollection<BlocksLanguageModule>(LocalizationUniquenessRepository.ModuleCollectionName);
            _provider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database);
            _uniqueness = new LocalizationUniquenessRepository(_provider.Object, NullLogger<LocalizationUniquenessRepository>.Instance);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private KeyManagementService ImportService(IKeyRepository keyRepository)
        {
            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(ILocalizationUniquenessRepository))).Returns(_uniqueness);
            var storageDriver = new Mock<IStorageDriverService>();
            // SPEC20: only the project's languages are imported.
            var languages = new Mock<ILanguageManagementService>();
            languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English" }, new() { LanguageCode = "de-DE", LanguageName = "German" } });
            return new KeyManagementService(keyRepository,
                new Mock<IKeyTimelineRepository>().Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object, NullLogger<KeyManagementService>.Instance, languages.Object,
                new Mock<IModuleManagementService>().Object, new Mock<IMessageClient>().Object, new Mock<IAssistantService>().Object,
                storageDriver.Object, new StorageHelper(NullLogger<StorageHelper>.Instance, storageDriver.Object), provider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        private static Task<bool> ImportCsv(KeyManagementService service, string csv) =>
            (Task<bool>)typeof(KeyManagementService).GetMethod("ImportCsvFile", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(service, new object[] { new MemoryStream(Encoding.UTF8.GetBytes(csv)), new FileResponse { Name = "keys.csv", ItemId = "file-1" } })!;

        [Fact]
        public async Task Spec7_C12_re_importing_after_a_write_failure_converges_to_one_row_per_key_with_the_files_values()
        {
            await _uniqueness.EnsureUniqueIndexesAsync(_tenantId);
            var repository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);

            // A stored key the file updates, and a new one it adds.
            (await ImportCsv(ImportService(repository), "ItemId,ModuleId,Module,KeyName,en-US\n,,auth,existing,Old\n")).Should().BeTrue();
            const string file = "ItemId,ModuleId,Module,KeyName,en-US,de-DE,de-DE_CharacterLength\n" +
                                ",,auth,existing,New,Neu,3\n" +
                                ",,auth,added,Added,Neu hinzu,9\n";

            var failing = DispatchProxy.Create<IKeyRepository, FailFirstKeyInsertProxy>();
            ((FailFirstKeyInsertProxy)(object)failing).Target = repository;
            (await ImportCsv(ImportService(failing), file)).Should().BeFalse();
            ((FailFirstKeyInsertProxy)(object)failing).Failed.Should().BeTrue();
            (await _keys.CountDocumentsAsync(k => k.KeyName == "added")).Should().Be(0, "the failed run stopped before inserting the new key");

            (await ImportCsv(ImportService(repository), file)).Should().BeTrue();

            var modules = await _modules.Find(FilterDefinition<BlocksLanguageModule>.Empty).ToListAsync();
            var module = modules.Should().ContainSingle(m => m.ModuleName == "auth").Subject;
            var keys = await _keys.Find(FilterDefinition<BlocksLanguageKey>.Empty).ToListAsync();
            keys.Should().HaveCount(2);
            keys.GroupBy(k => (k.ModuleId, k.KeyName)).Should().OnlyContain(g => g.Count() == 1);
            keys.Should().OnlyContain(k => k.ModuleId == module.ItemId);
            keys.Single(k => k.KeyName == "existing").Resources.Select(r => (r.Culture, r.Value))
                .Should().BeEquivalentTo(new[] { ("en-US", "New"), ("de-DE", "Neu") });
            keys.Single(k => k.KeyName == "added").Resources.Select(r => (r.Culture, r.Value, r.CharacterLength))
                .Should().BeEquivalentTo(new[] { ("en-US", "Added", 0), ("de-DE", "Neu hinzu", 9) });
        }
    }
}
