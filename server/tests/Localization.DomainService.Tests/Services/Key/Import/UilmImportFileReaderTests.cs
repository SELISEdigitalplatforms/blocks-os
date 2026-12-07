using System.Net;
using DomainService.Storage;
using FluentAssertions;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>#304 R7, H13: the download uses the named client and its deadline covers the body too.</summary>
    public sealed class UilmImportFileReaderTests
    {
        private static readonly FileResponse _file = new() { ItemId = "f1", Name = "keys.json", Url = "https://storage.test/f1", SizeInBytes = 10 };

        public UilmImportFileReaderTests() => TestBlocksContext.Set("reader-tenant");

        /// <summary>A body that sends its headers and then never ends (or fails), unless cancelled.</summary>
        private sealed class StalledStream : Stream
        {
            private readonly bool _fail;
            public StalledStream(bool fail) => _fail = fail;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_fail) throw new IOException("connection reset");
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return 0;
            }
        }

        private sealed class Handler : HttpMessageHandler
        {
            private readonly bool _fail;
            public Handler(bool fail) => _fail = fail;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream(_fail)) });
        }

        private static (IHttpClientFactory Factory, List<string> Names) Factory(bool fail)
        {
            var names = new List<string>();
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns((string name) =>
            {
                names.Add(name);
                return new HttpClient(new Handler(fail));
            });
            return (factory.Object, names);
        }

        [Fact]
        public async Task H13_a_body_that_stalls_past_the_deadline_is_a_failed_download()
        {
            var (factory, names) = Factory(fail: false);

            var result = await UilmImportFileReader.DownloadAsync(factory, _file, NullLogger.Instance, timeout: TimeSpan.FromMilliseconds(200));

            (result.ErrorCode, result.StatusCode).Should().Be(("FILE_DOWNLOAD_FAILED", 502));
            names.Should().Equal(UilmImportFileReader.HttpClientName);
        }

        [Fact]
        public async Task A_body_that_breaks_is_a_failed_download()
        {
            var (factory, _) = Factory(fail: true);

            var result = await UilmImportFileReader.DownloadAsync(factory, _file, NullLogger.Instance);

            result.ErrorCode.Should().Be("FILE_DOWNLOAD_FAILED");
        }
    }
}
