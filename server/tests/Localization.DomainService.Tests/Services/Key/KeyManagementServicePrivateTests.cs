using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using DomainService.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using StorageDriver;
using System.Reflection;
using System.Text;
using Xunit;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests
{
    public class KeyManagementServicePrivateTests
    {
        private readonly KeyManagementService _service;

        public KeyManagementServicePrivateTests()
        {
            var keyRepositoryMock = new Mock<IKeyRepository>();
            var keyTimelineRepositoryMock = new Mock<IKeyTimelineRepository>();
            var languageFileGenerationHistoryRepositoryMock = new Mock<ILanguageFileGenerationHistoryRepository>();
            var validatorMock = new Mock<FluentValidation.IValidator<KeyModel>>();
            var loggerMock = new Mock<ILogger<KeyManagementService>>();
            var languageServiceMock = new Mock<ILanguageManagementService>();
            var moduleServiceMock = new Mock<IModuleManagementService>();
            var messageClientMock = new Mock<IMessageClient>();
            var assistantServiceMock = new Mock<IAssistantService>();
            var storageDriverServiceMock = new Mock<IStorageDriverService>();
            var notificationServiceMock = new Mock<INotificationService>();
            var storageLogger = new Mock<ILogger<StorageHelper>>();
            var storageHelper = new StorageHelper(storageLogger.Object, storageDriverServiceMock.Object);

            // Storage mock to exercise ImportUilmFile early null branch
            storageDriverServiceMock.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .ReturnsAsync((FileResponse)null);

            _service = new KeyManagementService(
                keyRepositoryMock.Object,
                keyTimelineRepositoryMock.Object,
                languageFileGenerationHistoryRepositoryMock.Object,
                validatorMock.Object,
                loggerMock.Object,
                languageServiceMock.Object,
                moduleServiceMock.Object,
                messageClientMock.Object,
                assistantServiceMock.Object,
                storageDriverServiceMock.Object,
                storageHelper,
                Mock.Of<IServiceProvider>(),
                notificationServiceMock.Object,
                Mock.Of<IGlossaryRepository>()
            );
        }

        [Fact]
        public async Task ImportUilmFile_ReturnsFalseWhenFileMissing()
        {
            var request = new UilmImportEvent
            {
                FileId = "missing",
                ProjectKey = "proj"
            };

            var result = await _service.ImportUilmFile(request);

            result.Should().BeFalse();
        }
    }
}

