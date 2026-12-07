using System.Text;
using Blocks.DataTransfer;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Moq;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class ReadUploadTests
{
    /// <summary>Counts every byte read and serves as many bytes as asked for (an endless upload).</summary>
    private sealed class CountingStream(long length) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - BytesRead);
            Array.Fill(buffer, (byte)'a', offset, n);
            BytesRead += n;
            return n;
        }
    }

    private static IFormFile File(Stream stream, long declaredLength)
    {
        var file = new Mock<IFormFile>();
        file.SetupGet(f => f.Length).Returns(declaredLength);
        file.Setup(f => f.OpenReadStream()).Returns(stream);
        return file.Object;
    }

    [Fact]
    public async Task NullFile_IsFileRequiredAsync()
    {
        var act = () => Helper().ReadUploadAsync(null, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be("FILE_REQUIRED");
    }

    [Fact]
    public async Task EmptyFile_IsFileRequiredAsync()
    {
        var act = () => Helper().ReadUploadAsync(File(new MemoryStream(), 0), CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be("FILE_REQUIRED");
        error.Status.Should().Be(400);
    }

    [Fact]
    public async Task ExactLimit_IsReadAsync()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('x', 64));
        var helper = Helper(new DataTransferOptions { MaxImportFileBytes = 64 });

        var read = await helper.ReadUploadAsync(File(new MemoryStream(bytes), bytes.Length), CancellationToken.None);

        read.Should().Equal(bytes);
    }

    [Fact]
    public async Task DeclaredLengthOverTheLimit_IsRefusedWithoutReadingAsync()
    {
        using var stream = new CountingStream(65);
        var helper = Helper(new DataTransferOptions { MaxImportFileBytes = 64 });

        var act = () => helper.ReadUploadAsync(File(stream, 65), CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be("FILE_TOO_LARGE");
        error.Status.Should().Be(413);
        error.Values!["actualBytes"].Should().Be(65L);
        stream.BytesRead.Should().Be(0);
    }

    [Fact]
    public async Task ABodyLongerThanDeclared_IsReadAtMostOneBytePastTheLimitAsync()
    {
        using var stream = new CountingStream(10_000_000);
        var helper = Helper(new DataTransferOptions { MaxImportFileBytes = 100_000 });

        // The declared length lies: the stream holds far more than it says.
        var act = () => helper.ReadUploadAsync(File(stream, 10), CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be("FILE_TOO_LARGE");
        error.Values!["maxBytes"].Should().Be(100_000L);
        stream.BytesRead.Should().Be(100_001);
    }
}
