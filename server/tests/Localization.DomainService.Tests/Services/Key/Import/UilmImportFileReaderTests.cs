using System.Net;
using System.Text;
using DomainService.Storage;
using FluentAssertions;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>#304 R7, H13: the download uses the named client and its deadline covers the body too. #305 §6.8: the body is parsed as it arrives, hashed and size-limited.</summary>
    public sealed class UilmImportFileReaderTests
    {
        private static readonly string[] _english = { "en-US" };
        private static readonly FileResponse _file = new() { ItemId = "f1", Name = "keys.json", Url = "https://storage.test/f1", SizeInBytes = 10 };

        public UilmImportFileReaderTests() => TestBlocksContext.Set("reader-tenant");

        /// <summary>A body that sends its headers and then never ends (or fails), unless cancelled.</summary>
        private sealed class StalledStream : Stream
        {
            private readonly bool _fail;
            private byte[] _prefix;
            public StalledStream(bool fail, byte[]? prefix = null) { _fail = fail; _prefix = prefix ?? Array.Empty<byte>(); }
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
                if (_prefix.Length > 0)
                {
                    var sent = Math.Min(_prefix.Length, buffer.Length);
                    _prefix.AsMemory(0, sent).CopyTo(buffer);
                    _prefix = _prefix[sent..];
                    return sent;
                }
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

        private sealed class BodyHandler : HttpMessageHandler
        {
            private readonly byte[] _body;
            private readonly bool _announceLength;
            public BodyHandler(byte[] body, bool announceLength) { _body = body; _announceLength = announceLength; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                // Without a known length the content is sent as a stream of unknown size.
                HttpContent content = _announceLength ? new ByteArrayContent(_body) : new StreamContent(new UnknownLengthStream(_body));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }
        }

        private sealed class UnknownLengthStream : MemoryStream
        {
            public UnknownLengthStream(byte[] body) : base(body, writable: false) { }
            public override bool CanSeek => false;
        }

        private static (IHttpClientFactory Factory, List<string> Names) Factory(bool fail) => Factory(() => new Handler(fail));

        private static (IHttpClientFactory Factory, List<string> Names) Factory(Func<HttpMessageHandler> handler)
        {
            var names = new List<string>();
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns((string name) =>
            {
                names.Add(name);
                return new HttpClient(handler());
            });
            return (factory.Object, names);
        }

        private static FileResponse File(string name, long size = 10) => new() { ItemId = "f2", Name = name, Url = "https://storage.test/f2", SizeInBytes = size };

        [Fact]
        public async Task H13_a_body_that_stalls_past_the_deadline_is_a_failed_download()
        {
            var (factory, names) = Factory(fail: false);

            var result = await UilmImportFileReader.ReadAsync(factory, _file, NullLogger.Instance, timeout: TimeSpan.FromMilliseconds(200)).WaitAsync(TimeSpan.FromSeconds(30));

            (result.ErrorCode, result.StatusCode).Should().Be(("FILE_DOWNLOAD_FAILED", 502));
            names.Should().Equal(UilmImportFileReader.HttpClientName);
        }

        [Theory]
        [InlineData("k.json", "[{\"Module\":\"web\",\"KeyName\":\"a\"},")]
        [InlineData("k.csv", "ItemId,ModuleId,Module,KeyName,en-US\n,,web,a,A\n")]
        [InlineData("k.xlsx", "PK")]
        public async Task H13_a_body_that_stalls_part_way_is_a_failed_download_at_the_deadline_in_every_format(string name, string prefix)
        {
            var (factory, _) = Factory(() => new PrefixHandler(Encoding.UTF8.GetBytes(prefix)));
            var file = new FileResponse { ItemId = "f3", Name = name, Url = "https://storage.test/f3", SizeInBytes = 10 };

            var read = UilmImportFileReader.ReadAsync(factory, file, NullLogger.Instance, timeout: TimeSpan.FromMilliseconds(300));

            (await read.WaitAsync(TimeSpan.FromSeconds(30))).ErrorCode.Should().Be("FILE_DOWNLOAD_FAILED");
        }

        private sealed class PrefixHandler : HttpMessageHandler
        {
            private readonly byte[] _prefix;
            public PrefixHandler(byte[] prefix) => _prefix = prefix;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream(false, _prefix)) });
        }

        [Fact]
        public async Task A_body_that_breaks_is_a_failed_download()
        {
            var (factory, _) = Factory(fail: true);

            var result = await UilmImportFileReader.ReadAsync(factory, _file, NullLogger.Instance);

            result.ErrorCode.Should().Be("FILE_DOWNLOAD_FAILED");
        }

        [Fact]
        public async Task A_cancelled_caller_is_not_a_failed_download()
        {
            var (factory, _) = Factory(fail: false);
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

            var read = () => UilmImportFileReader.ReadAsync(factory, _file, NullLogger.Instance, cancellationToken: cancel.Token);

            await read.Should().ThrowAsync<OperationCanceledException>();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task S6_8_the_body_is_parsed_and_hashed_as_it_arrives(bool announceLength)
        {
            var body = Encoding.UTF8.GetBytes("[{\"Module\":\"web\",\"KeyName\":\"a\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"A\"}]}]");
            var (factory, _) = Factory(() => new BodyHandler(body, announceLength));

            var result = await UilmImportFileReader.ReadAsync(factory, File("k.json", body.Length), NullLogger.Instance);

            result.ErrorCode.Should().BeNull();
            result.Parsed!.Rows.Should().ContainSingle().Which.KeyName.Should().Be("a");
            result.Hash.Should().Be(UilmImportAnalyzer.Hash(body));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task D3_a_body_larger_than_the_limit_is_refused_with_413_even_when_its_metadata_is_smaller(bool announceLength)
        {
            var body = Encoding.UTF8.GetBytes("[" + new string(' ', 200) + "]");
            var (factory, _) = Factory(() => new BodyHandler(body, announceLength));

            var result = await UilmImportFileReader.ReadAsync(factory, File("k.json", 10), NullLogger.Instance, maxBytes: 100);

            (result.ErrorCode, result.StatusCode).Should().Be(("FILE_TOO_LARGE", 413));
        }

        [Fact]
        public async Task D3_declared_metadata_over_the_limit_is_refused_without_a_download()
        {
            var (factory, names) = Factory(fail: true);

            var result = await UilmImportFileReader.ReadAsync(factory, File("k.json", UilmImportLimits.MaxFileBytes + 1), NullLogger.Instance);

            (result.ErrorCode, result.StatusCode).Should().Be(("FILE_TOO_LARGE", 413));
            names.Should().BeEmpty();
        }

        [Fact]
        public async Task A_refused_file_is_its_parse_error_with_its_problems()
        {
            var (factory, _) = Factory(() => new BodyHandler(Encoding.UTF8.GetBytes("ItemId,ModuleId,Module,en-US\n1,m,web,x\n"), true));

            var result = await UilmImportFileReader.ReadAsync(factory, File("k.csv"), NullLogger.Instance);

            (result.ErrorCode, result.StatusCode).Should().Be(("MISSING_COLUMNS", 400));
            result.Problems!.Select(p => p.Message).Should().Equal("KeyName");
        }

        // ---------------------------------------------------------------- spec F1, F5

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task F1_the_project_cultures_reach_the_parser_and_null_keeps_every_culture(bool withCultures)
        {
            var body = Encoding.UTF8.GetBytes("ItemId,ModuleId,Module,KeyName,en-US,xx-1\n,,web,a,A,X\n");
            var (factory, _) = Factory(() => new BodyHandler(body, true));

            var result = await UilmImportFileReader.ReadAsync(factory, File("k.csv", body.Length), NullLogger.Instance,
                projectCultures: withCultures ? _english : null);

            result.ErrorCode.Should().BeNull();
            var cultures = result.Parsed!.Rows.Single().Resources.Select(r => r.Culture);
            if (withCultures)
            {
                cultures.Should().Equal("en-US");
                result.Parsed.SkippedCultures.Should().Equal("xx-1");
            }
            else
            {
                cultures.Should().Equal("en-US", "xx-1");
                result.Parsed.SkippedCultures.Should().BeEmpty();
            }
        }

        private static string[] SpoolFiles() =>
            Directory.GetFiles(Path.GetTempPath(), UilmImportFileReader.SpoolFilePrefix + "*");

        [Fact]
        public async Task F5_a_spooled_download_is_a_temp_file_deleted_when_closed()
        {
            var body = Encoding.UTF8.GetBytes("<xliff/>");
            var (factory, names) = Factory(() => new BodyHandler(body, announceLength: false));
            var before = SpoolFiles();

            var (file, code) = await UilmImportFileReader.SpoolAsync(factory, File("t.xlf", body.Length), NullLogger.Instance);

            code.Should().BeNull();
            names.Should().Equal(UilmImportFileReader.HttpClientName);
            await using (file!)
            {
                file!.Position.Should().Be(0);
                (await new StreamReader(file).ReadToEndAsync()).Should().Be("<xliff/>");
                SpoolFiles().Except(before).Should().ContainSingle();
            }
            SpoolFiles().Except(before).Should().BeEmpty();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task F5_a_spooled_download_past_the_limit_is_file_too_large_and_leaves_no_file(bool announceLength)
        {
            var (factory, _) = Factory(() => new BodyHandler(new byte[101], announceLength));
            var before = SpoolFiles();

            var (file, code) = await UilmImportFileReader.SpoolAsync(factory, File("t.xlf", 10), NullLogger.Instance, maxBytes: 100);

            file.Should().BeNull();
            code.Should().Be("FILE_TOO_LARGE");
            SpoolFiles().Except(before).Should().BeEmpty();
        }

        [Fact]
        public async Task F5_a_spooled_download_declared_past_the_limit_is_refused_without_a_request()
        {
            var (factory, names) = Factory(fail: true);

            var (file, code) = await UilmImportFileReader.SpoolAsync(factory, File("t.xlf", UilmImportLimits.MaxFileBytes + 1), NullLogger.Instance);

            (file, code).Should().Be(((FileStream?)null, "FILE_TOO_LARGE"));
            names.Should().BeEmpty();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task F5_a_spooled_download_that_stalls_past_its_deadline_or_breaks_is_a_failed_download(bool breaks)
        {
            var (factory, _) = Factory(fail: breaks);

            var (file, code) = await UilmImportFileReader.SpoolAsync(factory, _file, NullLogger.Instance, timeout: TimeSpan.FromMilliseconds(200)).WaitAsync(TimeSpan.FromSeconds(30));

            (file, code).Should().Be(((FileStream?)null, "FILE_DOWNLOAD_FAILED"));
        }

        [Fact]
        public async Task F5_a_spooled_download_with_a_failed_status_is_a_failed_download()
        {
            var (factory, _) = Factory(() => new StatusHandler());

            var (_, code) = await UilmImportFileReader.SpoolAsync(factory, File("t.xlf"), NullLogger.Instance);

            code.Should().Be("FILE_DOWNLOAD_FAILED");
        }

        [Fact]
        public async Task A_failed_status_is_a_failed_download()
        {
            var (factory, _) = Factory(() => new StatusHandler());

            var result = await UilmImportFileReader.ReadAsync(factory, File("k.json"), NullLogger.Instance);

            (result.ErrorCode, result.StatusCode).Should().Be(("FILE_DOWNLOAD_FAILED", 502));
        }

        private sealed class StatusHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        [Fact]
        public async Task The_hashing_stream_hashes_what_the_reader_skipped_and_refuses_bytes_past_its_limit()
        {
            var bytes = Encoding.UTF8.GetBytes("0123456789");
            using (var hashing = new UilmImportHashingStream(new MemoryStream(bytes), 10))
            {
                var first = new byte[3];
                (await hashing.ReadAsync(first)).Should().Be(3);
                (await hashing.FinishAsync(CancellationToken.None)).Should().Be(UilmImportAnalyzer.Hash(bytes));
                hashing.BytesRead.Should().Be(10);
            }

            using var small = new UilmImportHashingStream(new MemoryStream(bytes), 9);
            var refused = await FluentActions.Awaiting(() => small.FinishAsync(CancellationToken.None)).Should().ThrowAsync<UilmImportException>();
            (refused.Which.Code, refused.Which.StatusCode).Should().Be(("FILE_TOO_LARGE", 413));
        }
    }
}
