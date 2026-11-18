using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Shared.Tests.Hosting.FormLimits
{
    /// <summary>Records which actions ran.</summary>
    public sealed class UploadProbe
    {
        public ConcurrentQueue<string> Reached { get; } = new();
    }

    /// <summary>
    /// Shaped like the old hosts' form actions (os/logic <c>CertificateController.UploadCertificate</c>,
    /// data <c>FileController.UploadFileToLocalStorage</c>): <c>[ApiController]</c>, a form-bound file.
    /// </summary>
    [ApiController]
    public class UploadProbeController(UploadProbe probe) : ControllerBase
    {
        [HttpPost("~/api/{area}/upload")]
        public long Upload(string area, IFormFile? file)
        {
            probe.Reached.Enqueue(area);
            return file?.Length ?? 0;
        }

        /// <summary>A form without files (an IFormFile parameter makes [ApiController] accept multipart only).</summary>
        [HttpPost("~/api/{area}/form")]
        public long Form(string area, [FromForm] string? field)
        {
            probe.Reached.Enqueue(area + "-form");
            return field?.Length ?? 0;
        }

        /// <summary>Shaped like logic's <c>CertificateController.UploadCertificate</c>: an action limit below its area's.</summary>
        [HttpPost("~/api/logic/certificate")]
        [RequestFormLimits(MultipartBodyLengthLimit = 15 * 1024 * 1024)]
        public long Certificate(IFormFile? file)
        {
            probe.Reached.Enqueue("logic-certificate");
            return file?.Length ?? 0;
        }

        [HttpPost("~/api/data/big-upload")]
        [RequestFormLimits(MultipartBodyLengthLimit = 101 * 1024 * 1024)]
        public long BigUpload(IFormFile? file)
        {
            probe.Reached.Enqueue("data-big");
            return file?.Length ?? 0;
        }
    }
}

namespace Shared.Tests.Hosting
{
    using Shared.Tests.Hosting.FormLimits;

    /// <summary>
    /// The merged host's per-area limits must give what the area's old host gave (design §7.4: each area keeps its
    /// old host's behaviour). The old hosts set the limit globally (<c>Configure&lt;FormOptions&gt;</c> in each
    /// <c>Program.cs</c>: os/data/localization/monitor 15 MiB, logic 50 MiB + value 5 MiB). Over the limit, ASP.NET's
    /// form reader throws <see cref="InvalidDataException"/>; Genesis's <c>TenantValidationMiddleware</c>
    /// (<c>TenantContextHelper.ResolveTenantIdAsync</c>, for a request without a tenant header or query value)
    /// swallows it; MVC's <c>FormValueProviderFactory</c> hits the same cached failure, turns it into a model-state
    /// error, and <c>[ApiController]</c>'s <c>ModelStateInvalidFilter</c> answers 400 ValidationProblemDetails before
    /// the action runs. Genesis's <c>GlobalExceptionHandlerMiddleware</c> is never involved, and the answer is the
    /// same whether or not Genesis read the form first.
    /// <para>
    /// Every host here runs Genesis's real <c>ApplicationConfigurations.ConfigureApiBranchMiddleware</c> (tenant
    /// validation, exception handler, beforeAuthentication hook, authentication, authorization, rate limit,
    /// onboarding), preceded by the <c>UseRouting()</c> that Genesis's <c>ConfigureMicroserviceMiddleware</c> adds.
    /// </para>
    /// </summary>
    public sealed class AreaFormLimitsTests : IAsyncLifetime
    {
        private const long Mb = 1000 * 1000;
        private const long MiB = 1024 * 1024;
        private const string TenantDomain = "app.example.test";

        private enum Placement
        {
            /// <summary>An old host: global limits only.</summary>
            None,

            /// <summary>The merged Api, as documented: UseRouting, UseAreaFormLimits, then Genesis.</summary>
            BeforeGenesis,

            /// <summary>The wrong place: Genesis's beforeAuthentication hook, after tenant validation.</summary>
            BeforeAuthenticationHook,
        }

        private WebApplication _merged = null!;
        private WebApplication _misplaced = null!;
        private WebApplication _oldOs = null!;
        private WebApplication _oldLogic = null!;

        private static void AreaLimits(IApplicationBuilder app)
        {
            app.UseAreaFormLimits("os", 15 * MiB, null);
            app.UseAreaFormLimits("data", 15 * MiB, null);
            app.UseAreaFormLimits("logic", 50 * MiB, (int)(5 * MiB));
        }

        private static Tenant NewTenant() => new()
        {
            DbConnectionString = string.Empty,
            JwtTokenParameters = new() { PrivateCertificatePassword = string.Empty, IssueDate = DateTime.UnixEpoch },
        };

        public async Task InitializeAsync()
        {
            // The merged Api: a low global limit, so a pass proves the area limit applied to Genesis's read too.
            _merged = await StartAsync(o => o.MultipartBodyLengthLimit = 5 * MiB, Placement.BeforeGenesis);
            _misplaced = await StartAsync(o => o.MultipartBodyLengthLimit = 5 * MiB, Placement.BeforeAuthenticationHook);

            // The old hosts, as their Program.cs configured them.
            _oldOs = await StartAsync(o => o.MultipartBodyLengthLimit = 15 * 1024 * 1024, Placement.None);
            _oldLogic = await StartAsync(o =>
            {
                o.MultipartBodyLengthLimit = 50L * 1024 * 1024;
                o.ValueLengthLimit = (int)(5L * 1024 * 1024);
            }, Placement.None);
        }

        private static async Task<WebApplication> StartAsync(Action<FormOptions> globalLimits, Placement placement)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.Configure(globalLimits);
            builder.Services.AddSingleton<UploadProbe>();
            builder.Services.AddControllers().AddApplicationPart(typeof(UploadProbeController).Assembly);
            builder.Services.AddAuthentication();
            builder.Services.AddAuthorization();
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Returns(NewTenant);
            tenants.Setup(t => t.GetTenantByApplicationDomain(It.IsAny<string>())).Returns(NewTenant);
            builder.Services.AddSingleton(tenants.Object);
            builder.Services.AddSingleton(Mock.Of<ICryptoService>());
            builder.Services.AddSingleton<IBlocksSecret>(new BlocksSecret
            {
                DatabaseConnectionString = "mongodb://localhost:1",
                RootDatabaseName = "unused",
            });
            var app = builder.Build();

            if (placement == Placement.BeforeGenesis)
            {
                app.UseRouting();
                AreaLimits(app);
            }

            // Genesis ConfigureMicroserviceMiddleware: UseRouting(), then ConfigureApiBranchMiddleware.
            app.UseRouting();
            ApplicationConfigurations.ConfigureApiBranchMiddleware(
                app,
                beforeAuthentication: placement == Placement.BeforeAuthenticationHook ? AreaLimits : null);
            app.MapControllers();

            await app.StartAsync();
            return app;
        }

        public async Task DisposeAsync()
        {
            await _merged.DisposeAsync();
            await _misplaced.DisposeAsync();
            await _oldOs.DisposeAsync();
            await _oldLogic.DisposeAsync();
        }

        private static IReadOnlyCollection<string> Reached(WebApplication app) =>
            app.Services.GetRequiredService<UploadProbe>().Reached;

        /// <summary>
        /// Without a tenant header Genesis looks for the tenant in the form (reading it), then by the request's domain.
        /// </summary>
        private static async Task<(HttpStatusCode Status, string? ContentType, JsonElement? Body)> PostAsync(
            WebApplication app, string path, HttpContent content, bool tenantInHeader = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            request.Headers.Host = TenantDomain;
            if (tenantInHeader) request.Headers.Add(BlocksConstants.BlocksKey, "tenant-key");
            using var response = await app.GetTestClient().SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            JsonElement? body = text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : null;
            return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, body);
        }

        private static MultipartFormDataContent File(long bytes) =>
            new() { { new ByteArrayContent(new byte[bytes]), "file", "upload.bin" } };

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Over_the_area_limit_answers_what_the_old_host_answered(bool tenantInHeader)
        {
            var old = await PostAsync(_oldOs, "/api/os/upload", File(20 * Mb), tenantInHeader);
            var merged = await PostAsync(_merged, "/api/os/upload", File(20 * Mb), tenantInHeader);

            // The old os host's answer: 400 ValidationProblemDetails naming the form read failure.
            old.Status.Should().Be(HttpStatusCode.BadRequest);
            old.ContentType.Should().Be("application/problem+json");
            old.Body!.Value.GetProperty("title").GetString().Should().Be("One or more validation errors occurred.");
            old.Body!.Value.GetProperty("errors").GetProperty("").EnumerateArray().Single().GetString()
                .Should().Be("Failed to read the request form. Multipart body length limit 15728640 exceeded.");
            Reached(_oldOs).Should().BeEmpty();

            // The merged host gives exactly that, and the action never runs.
            merged.Status.Should().Be(old.Status);
            merged.ContentType.Should().Be(old.ContentType);
            merged.Body!.Value.GetProperty("title").GetString().Should().Be(old.Body!.Value.GetProperty("title").GetString());
            merged.Body!.Value.GetProperty("errors").GetRawText().Should().Be(old.Body!.Value.GetProperty("errors").GetRawText());
            Reached(_merged).Should().BeEmpty();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Under_the_area_limit_is_accepted_although_the_global_limit_is_lower(bool tenantInHeader)
        {
            var merged = await PostAsync(_merged, "/api/os/upload", File(10 * Mb), tenantInHeader);

            merged.Status.Should().Be(HttpStatusCode.OK);
            Reached(_merged).Should().Equal("os");
        }

        [Fact]
        public async Task Forty_mib_to_a_fifty_mib_area_is_accepted()
        {
            var merged = await PostAsync(_merged, "/api/logic/upload", File(40 * MiB));

            merged.Status.Should().Be(HttpStatusCode.OK);
            Reached(_merged).Should().Equal("logic");
        }

        [Fact]
        public async Task Value_limit_answers_what_the_old_logic_host_answered()
        {
            // ASP.NET applies ValueLengthLimit to url-encoded form values.
            HttpContent Content() => new FormUrlEncodedContent([new("field", new string('a', (int)(6 * MiB)))]);

            var old = await PostAsync(_oldLogic, "/api/logic/form", Content());
            var merged = await PostAsync(_merged, "/api/logic/form", Content());

            old.Status.Should().Be(HttpStatusCode.BadRequest);
            old.Body!.Value.GetProperty("errors").GetRawText().Should().Contain("5242880");
            merged.Status.Should().Be(old.Status);
            merged.Body!.Value.GetProperty("errors").GetRawText().Should().Be(old.Body!.Value.GetProperty("errors").GetRawText());
            Reached(_merged).Should().BeEmpty();
        }

        [Fact]
        public async Task Action_form_limits_take_precedence_over_the_area_limit()
        {
            var merged = await PostAsync(_merged, "/api/data/big-upload", File(20 * Mb));

            merged.Status.Should().Be(HttpStatusCode.OK);
            Reached(_merged).Should().Equal("data-big");
        }

        /// <summary>
        /// An action's own limit below its area's (logic's certificate upload, 15 MB in a 50 MiB area) is enforced
        /// whether or not Genesis read the form first. When Genesis's read fails on the action limit, MVC's
        /// <c>RequestFormLimitsFilter</c> sees no form yet and would put a fresh form feature over the half-read body:
        /// the file would then bind as missing (200, "file is required") instead of 400.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task An_action_limit_below_the_area_limit_is_enforced_even_after_Genesis_read_the_form(bool tenantInHeader)
        {
            var merged = await PostAsync(_merged, "/api/logic/certificate", File(16 * Mb), tenantInHeader);

            merged.Status.Should().Be(HttpStatusCode.BadRequest);
            merged.Body!.Value.GetProperty("errors").GetRawText().Should().Contain("Multipart body length limit 15728640 exceeded");
            Reached(_merged).Should().BeEmpty();
        }

        [Fact]
        public async Task Paths_outside_the_area_keep_the_global_limit()
        {
            var merged = await PostAsync(_merged, "/api/monitor/upload", File(6 * MiB));

            merged.Status.Should().Be(HttpStatusCode.BadRequest);
            Reached(_merged).Should().BeEmpty();
        }

        [Fact]
        public async Task In_the_beforeAuthentication_hook_it_is_refused_because_Genesis_already_read_the_form()
        {
            var misplaced = await PostAsync(_misplaced, "/api/os/upload", File(10 * Mb));

            misplaced.Status.Should().Be(HttpStatusCode.InternalServerError);
            Reached(_misplaced).Should().BeEmpty();

            // Same host with the tenant in a header: Genesis does not read the form, so the hook placement "works",
            // which is why only the no-header path above shows the ordering problem.
            var withHeader = await PostAsync(_misplaced, "/api/os/upload", File(10 * Mb), tenantInHeader: true);
            withHeader.Status.Should().Be(HttpStatusCode.OK);
        }

        [Fact]
        public void Unknown_area_is_refused()
        {
            var act = () => _merged.UseAreaFormLimits("iam", 15 * MiB, null);

            act.Should().Throw<ArgumentException>().WithMessage("*iam*");
        }
    }
}
