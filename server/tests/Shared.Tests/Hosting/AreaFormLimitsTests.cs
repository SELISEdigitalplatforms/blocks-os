using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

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
    /// form reader throws <see cref="InvalidDataException"/>; Genesis's tenant lookup
    /// (<c>TenantContextHelper.ResolveTenantIdAsync</c>) swallows it; MVC's <c>FormValueProviderFactory</c> hits the
    /// same cached failure, turns it into a model-state error, and <c>[ApiController]</c>'s
    /// <c>ModelStateInvalidFilter</c> answers 400 ValidationProblemDetails before the action runs. Genesis's
    /// <c>GlobalExceptionHandlerMiddleware</c> is never involved (nothing is thrown past MVC), and the answer is the
    /// same whether or not Genesis read the form first (tenant in a header: it does not).
    /// </summary>
    public sealed class AreaFormLimitsTests : IAsyncLifetime
    {
        private const long Mb = 1000 * 1000;
        private const long MiB = 1024 * 1024;

        private WebApplication _merged = null!;
        private WebApplication _oldOs = null!;
        private WebApplication _oldLogic = null!;

        public async Task InitializeAsync()
        {
            // The merged Api: no global limit of its own (a low one, so a pass proves the area limit applied).
            _merged = await StartAsync(globalLimits: o => o.MultipartBodyLengthLimit = 5 * MiB, app =>
            {
                app.UseAreaFormLimits("os", 15 * MiB, null);
                app.UseAreaFormLimits("data", 15 * MiB, null);
                app.UseAreaFormLimits("logic", 50 * MiB, (int)(5 * MiB));
            });

            // The old hosts, as their Program.cs configured them.
            _oldOs = await StartAsync(globalLimits: o => o.MultipartBodyLengthLimit = 15 * 1024 * 1024, _ => { });
            _oldLogic = await StartAsync(globalLimits: o =>
            {
                o.MultipartBodyLengthLimit = 50L * 1024 * 1024;
                o.ValueLengthLimit = (int)(5L * 1024 * 1024);
            }, _ => { });
        }

        private static async Task<WebApplication> StartAsync(Action<FormOptions> globalLimits, Action<WebApplication> areaLimits)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.Configure(globalLimits);
            builder.Services.AddSingleton<UploadProbe>();
            builder.Services.AddControllers().AddApplicationPart(typeof(UploadProbeController).Assembly);
            var app = builder.Build();

            app.UseRouting();
            areaLimits(app); // Genesis's beforeAuthentication hook: after routing, before the tenant lookup

            // Genesis TenantContextHelper: header, then query, then the form (failures ignored), before authentication.
            app.Use(async (context, next) =>
            {
                if (!context.Request.Headers.ContainsKey("x-blocks-key") && context.Request.HasFormContentType)
                {
                    try { await context.Request.ReadFormAsync(); } catch { /* as TenantContextHelper */ }
                }
                await next(context);
            });

            app.MapControllers();
            await app.StartAsync();
            return app;
        }

        public async Task DisposeAsync()
        {
            await _merged.DisposeAsync();
            await _oldOs.DisposeAsync();
            await _oldLogic.DisposeAsync();
        }

        private static IReadOnlyCollection<string> Reached(WebApplication app) =>
            app.Services.GetRequiredService<UploadProbe>().Reached;

        private static async Task<(HttpStatusCode Status, string? ContentType, JsonElement? Body)> PostAsync(
            WebApplication app, string path, HttpContent content, bool tenantInHeader)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            if (tenantInHeader) request.Headers.Add("x-blocks-key", "tenant-key");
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

        [Fact]
        public async Task Under_the_area_limit_is_accepted_although_the_global_limit_is_lower()
        {
            var merged = await PostAsync(_merged, "/api/os/upload", File(10 * Mb), tenantInHeader: false);

            merged.Status.Should().Be(HttpStatusCode.OK);
            Reached(_merged).Should().Equal("os");
        }

        [Fact]
        public async Task Forty_mib_to_a_fifty_mib_area_is_accepted()
        {
            var merged = await PostAsync(_merged, "/api/logic/upload", File(40 * MiB), tenantInHeader: false);

            merged.Status.Should().Be(HttpStatusCode.OK);
            Reached(_merged).Should().Equal("logic");
        }

        [Fact]
        public async Task Value_limit_answers_what_the_old_logic_host_answered()
        {
            // ASP.NET applies ValueLengthLimit to url-encoded form values.
            HttpContent Content() => new FormUrlEncodedContent([new("field", new string('a', (int)(6 * MiB)))]);

            var old = await PostAsync(_oldLogic, "/api/logic/form", Content(), tenantInHeader: false);
            var merged = await PostAsync(_merged, "/api/logic/form", Content(), tenantInHeader: false);

            old.Status.Should().Be(HttpStatusCode.BadRequest);
            old.Body!.Value.GetProperty("errors").GetRawText().Should().Contain("5242880");
            merged.Status.Should().Be(old.Status);
            merged.Body!.Value.GetProperty("errors").GetRawText().Should().Be(old.Body!.Value.GetProperty("errors").GetRawText());
            Reached(_merged).Should().BeEmpty();
        }

        [Fact]
        public async Task Action_form_limits_take_precedence_over_the_area_limit()
        {
            var merged = await PostAsync(_merged, "/api/data/big-upload", File(20 * Mb), tenantInHeader: false);

            merged.Status.Should().Be(HttpStatusCode.OK);
            Reached(_merged).Should().Equal("data-big");
        }

        [Fact]
        public async Task Paths_outside_the_area_keep_the_global_limit()
        {
            var merged = await PostAsync(_merged, "/api/monitor/upload", File(6 * MiB), tenantInHeader: false);

            merged.Status.Should().Be(HttpStatusCode.BadRequest);
            Reached(_merged).Should().BeEmpty();
        }

        [Fact]
        public void Unknown_area_is_refused()
        {
            var act = () => _merged.UseAreaFormLimits("iam", 15 * MiB, null);

            act.Should().Throw<ArgumentException>().WithMessage("*iam*");
        }
    }
}
