using System.Net;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Shared.Tests.Hosting;

public sealed class AreaFormLimitsTests : IAsyncLifetime
{
    private const long Mb = 1000 * 1000;
    private const long MiB = 1024 * 1024;

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private readonly List<string> _reached = [];

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        // A global limit below every area's, so a pass proves the area limit was applied.
        builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 5 * MiB);
        _app = builder.Build();

        _app.UseRouting();
        _app.UseAreaFormLimits("os", 15 * MiB, null);
        _app.UseAreaFormLimits("data", 15 * MiB, null);
        _app.UseAreaFormLimits("logic", 50 * MiB, (int)(5 * MiB));

        // Genesis resolving the tenant: reads the form before authentication and ignores failures.
        _app.Use(async (context, next) =>
        {
            if (context.Request.HasFormContentType)
            {
                try { await context.Request.ReadFormAsync(); } catch { /* as TenantContextHelper */ }
            }
            await next(context);
        });

        _app.MapPost("/api/{area}/upload", async (HttpContext context, string area) =>
        {
            _reached.Add(area);
            try
            {
                var form = await context.Request.ReadFormAsync();
                return Results.Ok(form.Files.Sum(f => f.Length));
            }
            catch (InvalidDataException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        });
        _app.MapPost("/api/data/big-upload", async (HttpContext context) =>
            {
                _reached.Add("data-big");
                var form = await context.Request.ReadFormAsync();
                return Results.Ok(form.Files.Sum(f => f.Length));
            })
            .WithMetadata(new RequestFormLimitsAttribute { MultipartBodyLengthLimit = 101 * MiB });

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private Task<HttpResponseMessage> UploadAsync(string path, long bytes)
    {
        var content = new MultipartFormDataContent
        {
            { new ByteArrayContent(new byte[bytes]), "file", "upload.bin" },
        };
        return _client.PostAsync(path, content);
    }

    [Fact]
    public async Task Over_the_area_limit_is_413_before_the_action()
    {
        using var response = await UploadAsync("/api/os/upload", 20 * Mb);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        _reached.Should().BeEmpty();
    }

    [Fact]
    public async Task Under_the_area_limit_is_accepted_although_the_global_limit_is_lower()
    {
        using var response = await UploadAsync("/api/os/upload", 10 * Mb);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be((10 * Mb).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Forty_mib_to_a_fifty_mib_area_is_accepted()
    {
        using var response = await UploadAsync("/api/logic/upload", 40 * MiB);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _reached.Should().Equal("logic");
    }

    [Fact]
    public async Task Value_limit_is_applied_to_the_form_read()
    {
        // ASP.NET applies ValueLengthLimit to url-encoded form values.
        var content = new FormUrlEncodedContent([new("field", new string('a', (int)(6 * MiB)))]);

        using var response = await _client.PostAsync("/api/logic/upload", content);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("5242880");
    }

    [Fact]
    public async Task Paths_outside_the_area_keep_the_global_limit()
    {
        using var response = await UploadAsync("/api/monitor/upload", 6 * MiB);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _reached.Should().Equal("monitor");
    }

    [Fact]
    public async Task Action_form_limits_take_precedence_over_the_area_limit()
    {
        using var response = await UploadAsync("/api/data/big-upload", 20 * Mb);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public void Unknown_area_is_refused()
    {
        var act = () => _app.UseAreaFormLimits("iam", 15 * MiB, null);

        act.Should().Throw<ArgumentException>().WithMessage("*iam*");
    }
}
