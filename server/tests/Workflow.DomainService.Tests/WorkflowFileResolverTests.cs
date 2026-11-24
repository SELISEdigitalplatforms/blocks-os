using System.Net;
using Blocks.Genesis;
using DomainService.Storage;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using StorageDriver;
using Workflow.DomainService.Services;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// <see cref="WorkflowFileResolver"/>: identity (H9, D7/C18), access through Storage (C1, C12), limits
    /// (C2, C3), download failures (C7) and temp files (C10).
    /// </summary>
    public sealed class WorkflowFileResolverTests : IDisposable
    {
        private static readonly byte[] Hello = "hello world"u8.ToArray();
        private readonly FakeStorage _storage = new();
        private readonly WorkflowTempFiles _temp = new();

        public WorkflowFileResolverTests()
        {
            _storage.Add("f1", "a.pdf", Hello);
        }

        public void Dispose()
        {
            _temp.Dispose();
            BlocksContext.SetContext(null, false);
        }

        private static BlocksContext Context(string tenantId, string userId, string organizationId) =>
            BlocksContext.Create(
                tenantId: tenantId, roles: [], userId: userId, isAuthenticated: userId.Length > 0, requestUri: string.Empty,
                organizationId: organizationId, expireOn: DateTime.UtcNow.AddHours(1), email: string.Empty, permissions: [],
                userName: userId, phoneNumber: string.Empty, displayName: userId, oauthToken: string.Empty,
                originalTenantId: tenantId, applicationDomain: string.Empty);

        private static WorkflowFileRequest[] One(string id, string key = "doc") => [new WorkflowFileRequest(id, key)];

        private Task<IReadOnlyList<WorkflowResolvedFile>> Resolve(
            WorkflowFileRequest[] files, string workflowOrganization = "org-1", WorkflowFileOptions? options = null, long used = 0, CancellationToken ct = default)
            => _storage.Resolver(options).ResolveAsync(files, new WorkflowFileScope("tenant-1", workflowOrganization, used), _temp, ct);

        [Fact]
        public async Task A_run_with_a_caller_reads_as_that_caller_without_changing_the_context()
        {
            var caller = Context("tenant-1", "user-7", "org-1");
            BlocksContext.SetContext(caller, false);

            var files = await Resolve(One("f1"));

            _storage.Calls.Should().ContainSingle().Which.Should().Be(new FakeStorage.Call("f1", "user-7", "tenant-1", "org-1"));
            BlocksContext.GetContext().Should().BeSameAs(caller);
            var file = files.Should().ContainSingle().Subject;
            file.Name.Should().Be("a.pdf");
            file.ContentType.Should().Be("application/pdf");
            file.Length.Should().Be(Hello.Length);
            file.Key.Should().Be("doc");
            (await File.ReadAllBytesAsync(file.TempPath)).Should().Equal(Hello);
        }

        [Fact]
        public async Task A_run_without_a_caller_reads_as_the_service_principal_in_the_runs_tenant_and_organization()
        {
            var ambient = Context("tenant-1", string.Empty, "org-1");
            BlocksContext.SetContext(ambient, false);

            await Resolve(One("f1"), workflowOrganization: "other-org");

            _storage.Calls.Should().ContainSingle().Which.Should().Be(new FakeStorage.Call("f1", "blocks-workflow-service", "tenant-1", "org-1"));
            BlocksContext.GetContext().Should().BeSameAs(ambient, "the ambient context is restored");
        }

        [Fact]
        public async Task Without_a_caller_or_a_run_organization_the_workflows_organization_is_used()
        {
            BlocksContext.SetContext(null, false);

            var files = await Resolve(One("f1"), workflowOrganization: "org-1");

            files.Should().ContainSingle();
            _storage.Calls.Should().ContainSingle().Which.Should().Be(new FakeStorage.Call("f1", "blocks-workflow-service", "tenant-1", "org-1"));
        }

        [Fact]
        public async Task The_service_principal_id_comes_from_the_options()
        {
            await Resolve(One("f1"), options: new WorkflowFileOptions { SystemUserId = "custom-principal" });

            _storage.Calls.Single().UserId.Should().Be("custom-principal");
        }

        [Fact]
        public async Task C18_a_file_of_another_organization_is_not_readable_by_the_service_principal()
        {
            _storage.Add("f2", "b.txt", Hello, organizationId: "org-2");

            var act = () => Resolve(One("f2"), workflowOrganization: "org-1");

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Code.Should().Be("FileNotReadable");
            _storage.Server.Downloads.Should().Be(0);
        }

        [Fact]
        public async Task C18_no_organization_anywhere_reads_nothing_and_is_not_readable()
        {
            var act = () => Resolve(One("f1"), workflowOrganization: "  ");

            var error = (await act.Should().ThrowAsync<WorkflowFileException>()).Which;
            error.Code.Should().Be("FileNotReadable");
            error.Message.Should().Be("File 'f1' in 'doc' could not be read. It is missing, or this workflow run has no access to it.");
            _storage.Calls.Should().BeEmpty("Storage is never asked with an empty organization");
        }

        [Fact]
        public void ServiceOrganization_prefers_the_runs_organization_then_the_workflows()
        {
            var scope = new WorkflowFileScope("tenant-1", " org-w ");
            WorkflowFileResolver.ServiceOrganization(Context("t", "", "org-r"), scope).Should().Be("org-r");
            WorkflowFileResolver.ServiceOrganization(Context("t", "", ""), scope).Should().Be("org-w");
            WorkflowFileResolver.ServiceOrganization(null, scope).Should().Be("org-w");
            WorkflowFileResolver.ServiceOrganization(null, new WorkflowFileScope("t", null!)).Should().BeEmpty();
        }

        [Fact]
        public async Task C1_a_missing_file_is_not_readable()
        {
            var act = () => Resolve(One("missing-id"));

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Message
                .Should().Be("File 'missing-id' in 'doc' could not be read. It is missing, or this workflow run has no access to it.");
        }

        [Fact]
        public async Task C12_a_file_of_another_tenant_is_not_readable_and_not_downloaded()
        {
            _storage.Add("t2", "x.txt", Hello, tenantId: "tenant-2");
            BlocksContext.SetContext(Context("tenant-1", "user-7", "org-1"), false);

            var act = () => Resolve(One("t2"));

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Code.Should().Be("FileNotReadable");
            _storage.Server.Downloads.Should().Be(0);
        }

        [Fact]
        public async Task No_storage_driver_in_the_host_means_not_readable()
        {
            var resolver = new WorkflowFileResolver(new NamedClientFactory(), Options.Create(new WorkflowFileOptions()));

            var act = () => resolver.ResolveAsync(One("f1"), new WorkflowFileScope("tenant-1", "org-1"), _temp);

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Code.Should().Be("FileNotReadable");
        }

        [Fact]
        public async Task No_files_asks_nothing()
        {
            (await Resolve([])).Should().BeEmpty();
            _storage.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task C2_more_files_than_allowed_reads_none()
        {
            var ids = Enumerable.Range(0, 11).Select(i => new WorkflowFileRequest("f1", "doc")).ToArray();

            var act = () => Resolve(ids);

            var error = (await act.Should().ThrowAsync<WorkflowFileException>()).Which;
            error.Code.Should().Be("TooManyFiles");
            error.Message.Should().Be("The request has 11 files; at most 10 are allowed.");
            _storage.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task C3_a_file_whose_declared_size_does_not_fit_is_not_downloaded()
        {
            var act = () => Resolve(One("f1"), options: new WorkflowFileOptions { MaxTotalBytes = 10 });

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Code.Should().Be("BodyTooLarge");
            _storage.Server.Downloads.Should().Be(0);
        }

        [Fact]
        public async Task C3_bytes_already_used_count_toward_the_limit()
        {
            var act = () => Resolve(One("f1"), options: new WorkflowFileOptions { MaxTotalBytes = 20 }, used: 10);

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Code.Should().Be("BodyTooLarge");
        }

        [Fact]
        public async Task C3_the_download_stops_as_soon_as_the_running_total_passes_the_limit()
        {
            // Storage reports no size and the server sends no length: only counting can stop it.
            _storage.AddGenerated("big", "big.bin", 3 * 1024 * 1024);
            _storage.Driver
                .Setup(d => d.GetUrlForDownloadFileAsync(It.Is<GetFileRequest>(r => r.FileId == "big")))
                .ReturnsAsync(new FileResponse { ItemId = "big", Name = "big.bin", Url = FakeStorage.UrlPrefix + "big" });
            _storage.Server.HideLength = true;

            var act = () => Resolve(One("big"), options: new WorkflowFileOptions { MaxTotalBytes = 1024 * 1024 });

            var error = (await act.Should().ThrowAsync<WorkflowFileException>()).Which;
            error.Code.Should().Be("BodyTooLarge");
            error.Message.Should().Be("Files and binary data total more than 1 MiB.");
            _temp.Paths.Should().ContainSingle();
            new FileInfo(_temp.Paths[0]).Length.Should().BeLessThanOrEqualTo(1024 * 1024);
        }

        [Fact]
        public async Task C3_a_server_length_over_the_limit_stops_before_reading()
        {
            _storage.Driver
                .Setup(d => d.GetUrlForDownloadFileAsync(It.Is<GetFileRequest>(r => r.FileId == "f1")))
                .ReturnsAsync(new FileResponse { ItemId = "f1", Name = "a.pdf", Url = FakeStorage.UrlPrefix + "f1" });

            var act = () => Resolve(One("f1"), options: new WorkflowFileOptions { MaxTotalBytes = 5 });

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Code.Should().Be("BodyTooLarge");
            _temp.Paths.Should().BeEmpty();
        }

        [Fact]
        public void The_size_message_names_bytes_when_the_limit_is_not_whole_mebibytes()
        {
            WorkflowFileException.TooLarge(1000).Message.Should().Be("Files and binary data total more than 1000 bytes.");
            WorkflowFileException.TooLarge(52428800).Message.Should().Be("Files and binary data total more than 50 MiB.");
        }

        [Fact]
        public async Task C7_a_failed_download_names_the_status()
        {
            _storage.Server.Failures["f1"] = HttpStatusCode.Forbidden;

            var act = () => Resolve(One("f1"));

            var error = (await act.Should().ThrowAsync<WorkflowFileException>()).Which;
            error.Code.Should().Be("FileDownloadFailed");
            error.Message.Should().Be("File 'f1' could not be downloaded (status 403).");
            error.Message.Should().NotContain(FakeStorage.UrlPrefix);
        }

        [Fact]
        public async Task C7_a_download_over_the_timeout_fails()
        {
            _storage.Server.Stalls.Add("f1");

            var act = () => Resolve(One("f1"), options: new WorkflowFileOptions { DownloadTimeoutSeconds = 1 });

            var error = (await act.Should().ThrowAsync<WorkflowFileException>()).Which;
            error.Code.Should().Be("FileDownloadFailed");
            error.Message.Should().Be("File 'f1' could not be downloaded (timeout).");
        }

        [Fact]
        public async Task A_cancelled_run_is_a_cancellation_not_a_timeout()
        {
            _storage.Server.Stalls.Add("f1");
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

            var act = () => Resolve(One("f1"), ct: cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task A_connection_failure_is_a_failed_download()
        {
            var factory = new NamedClientFactory().With(WorkflowFileResolver.HttpClientName, new ThrowingHandler());
            var resolver = new WorkflowFileResolver(factory, Options.Create(new WorkflowFileOptions()), _storage.Driver.Object);

            var act = () => resolver.ResolveAsync(One("f1"), new WorkflowFileScope("tenant-1", "org-1"), _temp);

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Message
                .Should().Be("File 'f1' could not be downloaded (connection failed).");
        }

        [Fact]
        public async Task C7_a_download_that_breaks_part_way_is_a_failed_download()
        {
            var factory = new NamedClientFactory().With(WorkflowFileResolver.HttpClientName, new BreakingHandler());
            var resolver = new WorkflowFileResolver(factory, Options.Create(new WorkflowFileOptions()), _storage.Driver.Object);

            var act = () => resolver.ResolveAsync(One("f1"), new WorkflowFileScope("tenant-1", "org-1"), _temp);

            var error = (await act.Should().ThrowAsync<WorkflowFileException>()).Which;
            error.Code.Should().Be("FileDownloadFailed");
            error.Message.Should().Be("File 'f1' could not be downloaded (connection failed).");
        }

        [Fact]
        public async Task C7_a_storage_lookup_over_the_timeout_fails()
        {
            var driver = new Mock<IStorageDriverService>();
            driver.Setup(d => d.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                .Returns(new TaskCompletionSource<FileResponse?>().Task);
            var resolver = new WorkflowFileResolver(new NamedClientFactory(),
                Options.Create(new WorkflowFileOptions { DownloadTimeoutSeconds = 1 }), driver.Object);

            var act = () => resolver.ResolveAsync(One("f1"), new WorkflowFileScope("tenant-1", "org-1"), _temp);

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Message
                .Should().Be("File 'f1' could not be downloaded (timeout).");
        }

        [Fact]
        public async Task C9_temp_files_are_readable_by_their_owner_only()
        {
            if (OperatingSystem.IsWindows()) return;
            var file = (await Resolve(One("f1"))).Single();

            File.GetUnixFileMode(file.TempPath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        [Fact]
        public async Task A_storage_error_is_a_failed_download()
        {
            var driver = new Mock<IStorageDriverService>();
            driver.Setup(d => d.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>())).ThrowsAsync(new InvalidOperationException("db down"));
            var resolver = new WorkflowFileResolver(new NamedClientFactory(), Options.Create(new WorkflowFileOptions()), driver.Object);

            var act = () => resolver.ResolveAsync(One("f1"), new WorkflowFileScope("tenant-1", "org-1"), _temp);

            (await act.Should().ThrowAsync<WorkflowFileException>()).Which.Message
                .Should().Be("File 'f1' could not be downloaded (storage error).");
        }

        [Fact]
        public async Task C10_disposing_the_temp_files_deletes_every_downloaded_file()
        {
            _storage.Add("f2", "b.png", [1, 2, 3]);
            var files = await Resolve([new("f1", "a"), new("f2", "b")]);
            files.Select(f => f.ContentType).Should().Equal("application/pdf", "image/png");
            files.Should().OnlyContain(f => File.Exists(f.TempPath));

            _temp.Dispose();

            files.Should().OnlyContain(f => !File.Exists(f.TempPath));
            _temp.Paths.Should().BeEmpty();
        }

        [Fact]
        public async Task C10_a_failure_part_way_leaves_the_earlier_files_registered_for_deletion()
        {
            _storage.Server.Failures["f2"] = HttpStatusCode.InternalServerError;
            _storage.Add("f2", "b.png", [1, 2, 3]);

            var act = () => Resolve([new("f1", "a"), new("f2", "b")]);

            await act.Should().ThrowAsync<WorkflowFileException>();
            var path = _temp.Paths.Should().ContainSingle().Subject;
            File.Exists(path).Should().BeTrue();
            _temp.Dispose();
            File.Exists(path).Should().BeFalse();
        }

        [Fact]
        public void Disposing_ignores_a_temp_file_that_is_already_gone()
        {
            using var temp = new WorkflowTempFiles();
            using (temp.CreateForWrite(out var path)) { }
            File.Delete(temp.Paths[0]);

            var act = () => temp.Dispose();

            act.Should().NotThrow();
        }

        [Theory]
        [InlineData("report.pdf", "report.pdf")]
        [InlineData("dir/sub\\x.txt", "dir_sub_x.txt")]
        [InlineData("a\r\nb.txt", "a  b.txt")]
        [InlineData("   ", "file-id")]
        [InlineData(null, "file-id")]
        public void FileName_strips_directories_and_line_breaks(string? name, string expected)
            => WorkflowFileResolver.FileName(name, "file-id").Should().Be(expected);

        [Fact]
        public void The_engine_registers_the_resolver_and_its_options()
        {
            var services = new ServiceCollection();
            services.AddWorkflowExecutionEngine();
            services.AddSingleton(Mock.Of<StorageDriver.IStorageDriverService>());
            services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

            using var provider = services.BuildServiceProvider();

            provider.GetRequiredService<IWorkflowFileResolver>().Should().BeOfType<WorkflowFileResolver>();
            var options = provider.GetRequiredService<IOptions<WorkflowFileOptions>>().Value;
            options.SystemUserId.Should().Be("blocks-workflow-service");
            options.DownloadTimeoutSeconds.Should().Be(120);
            options.MaxFileCount.Should().Be(10);
            options.MaxTotalBytes.Should().Be(52428800);
        }

        /// <summary>Answers with a body that fails after a few bytes, like a reset connection.</summary>
        private sealed class BreakingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BreakingStream()) });
        }

        private sealed class BreakingStream : MemoryStream
        {
            private int _reads;

            public BreakingStream() : base(new byte[1024]) { }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
                => _reads++ == 0 ? base.ReadAsync(buffer[..10], cancellationToken) : throw new IOException("reset");

            public override int Read(byte[] buffer, int offset, int count)
                => _reads++ == 0 ? base.Read(buffer, offset, Math.Min(count, 10)) : throw new IOException("reset");
        }

        private sealed class ThrowingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => throw new HttpRequestException("refused");
        }
    }
}
