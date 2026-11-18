using Api.Composition.Logic;
using Api.Controllers.Logic;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Moq;

namespace Api.Tests.Logic.Controllers
{
    /// <summary>
    /// logic's <c>Certificate/UploadCertificate</c> hands the file and the third-party flag to the certificate storage and
    /// answers what it answers. Logic's certificate storage is internal to <c>Storage.DomainService</c> since the Common
    /// split, so the controller reaches it through <see cref="ILogicCertificateUpload"/> (the same four cases as before).
    /// </summary>
    public class CertificateControllerTests
    {
        private readonly Mock<ILogicCertificateUpload> _service = new();
        private readonly CertificateController _controller;

        public CertificateControllerTests()
        {
            _controller = new CertificateController(_service.Object);
        }

        private static FormFile CertificateFile(string fileName = "public.pfx")
        {
            var bytes = "certificate-bytes"u8.ToArray();
            return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "Certificate", fileName);
        }

        [Fact]
        public async Task UploadCertificate_HandsTheFileAndFlagToTheService()
        {
            var file = CertificateFile();
            _service.Setup(s => s.UploadAsync(It.IsAny<IFormFile?>(), It.IsAny<bool>()))
                    .ReturnsAsync(new LogicUploadCertificateResponse { IsSuccess = true });

            await _controller.UploadCertificate(file, isThirdParty: true);

            _service.Verify(s => s.UploadAsync(file, true), Times.Once);
        }

        [Fact]
        public async Task UploadCertificate_CarriesAFalseThirdPartyFlagThrough()
        {
            _service.Setup(s => s.UploadAsync(It.IsAny<IFormFile?>(), It.IsAny<bool>()))
                    .ReturnsAsync(new LogicUploadCertificateResponse { IsSuccess = true });

            await _controller.UploadCertificate(CertificateFile(), isThirdParty: false);

            _service.Verify(s => s.UploadAsync(It.IsAny<IFormFile?>(), false), Times.Once);
        }

        [Fact]
        public async Task UploadCertificate_ReturnsTheServiceResponseUnchanged()
        {
            var expected = new LogicUploadCertificateResponse
            {
                IsSuccess = true,
                DownloadUrl = "https://account.blob.core.windows.net/certificates/tenant-123_3rdparty"
            };
            _service.Setup(s => s.UploadAsync(It.IsAny<IFormFile?>(), It.IsAny<bool>())).ReturnsAsync(expected);

            var result = await _controller.UploadCertificate(CertificateFile(), isThirdParty: true);

            result.Should().BeSameAs(expected);
        }

        [Fact]
        public async Task UploadCertificate_LetsTheServiceRejectAMissingFile()
        {
            // The client can post the form without the file part; binding yields null rather than
            // failing, so the rejection has to come from the service, not the controller.
            _service.Setup(s => s.UploadAsync(It.IsAny<IFormFile?>(), It.IsAny<bool>()))
                    .ReturnsAsync(new LogicUploadCertificateResponse { IsSuccess = false });

            var result = await _controller.UploadCertificate(certificate: null, isThirdParty: true);

            result.IsSuccess.Should().BeFalse();
            _service.Verify(s => s.UploadAsync(null, true), Times.Once);
        }
    }
}
