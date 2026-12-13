using System.Text;
using System.Text.Json;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Mvc;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class DataTransferFiltersTests
{
    private static DefaultHttpContext Http(long maxBytes = 5242880)
    {
        var services = new ServiceCollection()
            .AddSingleton(Options.Create(new DataTransferOptions { MaxImportFileBytes = maxBytes }))
            .BuildServiceProvider();
        return new DefaultHttpContext { RequestServices = services };
    }

    private static ActionContext Action(HttpContext http) => new(http, new RouteData(), new ActionDescriptor());

    private static (int? Status, string Body) Handle(Exception exception, HttpContext? http = null)
    {
        var context = new ExceptionContext(Action(http ?? Http()), []) { Exception = exception };
        new DataTransferErrorFilterAttribute().OnException(context);
        if (!context.ExceptionHandled) return (null, string.Empty);
        var result = context.Result.Should().BeOfType<JsonResult>().Which;
        return (result.StatusCode, JsonSerializer.Serialize(result.Value, (JsonSerializerOptions)result.SerializerSettings!));
    }

    /// <summary>Every request error the helper raises, from the helper itself.</summary>
    public static TheoryData<string, int> Codes() => new()
    {
        { "FILE_REQUIRED", 400 },
        { "FILE_TOO_LARGE", 413 },
        { "INVALID_FILE", 400 },
        { "WRONG_FORMAT", 400 },
        { "UNSUPPORTED_VERSION", 400 },
        { "NO_ITEMS", 400 },
        { "TOO_MANY_ITEMS", 400 },
        { "INVALID_CHOICES", 400 },
        { "EXPORT_NO_ITEMS", 400 },
        { "EXPORT_TOO_MANY_ITEMS", 400 },
        { "EXPORT_TOO_LARGE", 400 },
    };

    private static DataTransferException Raise(string code)
    {
        var helper = Helper(new DataTransferOptions { MaxImportFileBytes = 64, MaxImportItems = 1 });
        var schedule = new Blocks.DataTransfer.Contracts.EnvelopeReadOptions { ExpectedFormat = "f", CurrentVersion = 1 };
        Action act = code switch
        {
            "FILE_REQUIRED" => () => helper.ReadUploadAsync(null, default).GetAwaiter().GetResult(),
            "FILE_TOO_LARGE" => () => helper.Unwrap(new byte[65], schedule),
            "INVALID_FILE" => () => helper.Unwrap("{\"secret\":\"hunter2\""u8.ToArray(), schedule),
            "WRONG_FORMAT" => () => helper.Unwrap("{\"format\":\"g\"}"u8.ToArray(), schedule),
            "UNSUPPORTED_VERSION" => () => helper.Unwrap("{\"format\":\"f\",\"schemaVersion\":3}"u8.ToArray(), schedule),
            "NO_ITEMS" => () => helper.EnsureItemCount(0),
            "TOO_MANY_ITEMS" => () => helper.EnsureItemCount(2),
            "INVALID_CHOICES" => () => helper.ValidateChoices(new Blocks.DataTransfer.Contracts.ImportApplyRequest<object>
            {
                Items = ["password=hunter2"],
                Rows = [new() { Key = "9", Action = "create" }],
            }, []),
            "EXPORT_NO_ITEMS" => () => helper.Wrap<object>("f", 1, [], [], [], new()),
            "EXPORT_TOO_MANY_ITEMS" => () => helper.Wrap<object>("f", 1, [1, 2], [], [], new()),
            "EXPORT_TOO_LARGE" => () => helper.Serialize(helper.Wrap<object>("f", 1, [new string('x', 100)], [], [], new())),
            _ => throw new ArgumentOutOfRangeException(nameof(code)),
        };
        return act.Should().Throw<DataTransferException>().Which;
    }

    [Theory]
    [MemberData(nameof(Codes))]
    public void ExceptionFilter_AnswersEachCode_InTheCodeValuesShape(string code, int status)
    {
        var exception = Raise(code);
        exception.Code.Should().Be(code);

        var (answered, body) = Handle(exception);

        answered.Should().Be(status);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("code").GetString().Should().Be(code);
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().BeSubsetOf(["code", "values"]);
        body.Should().NotContain("hunter2").And.NotContain("at Blocks.");
    }

    [Fact]
    public void ExceptionFilter_ValuesAreCamelCaseKeysAsGiven()
    {
        var (status, body) = Handle(Raise("TOO_MANY_ITEMS"));

        status.Should().Be(400);
        body.Should().Be("""{"code":"TOO_MANY_ITEMS","values":{"count":2,"max":1}}""");
    }

    [Fact]
    public void ExceptionFilter_KestrelBodyTooLarge_IsFileTooLarge()
    {
        var (status, body) = Handle(new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge), Http(1234));

        status.Should().Be(413);
        body.Should().Be("""{"code":"FILE_TOO_LARGE","values":{"maxBytes":1234}}""");
    }

    [Fact]
    public void ExceptionFilter_OtherExceptions_AreLeftToTheHost()
    {
        Handle(new InvalidOperationException("boom")).Status.Should().BeNull();
        Handle(new BadHttpRequestException("bad", StatusCodes.Status400BadRequest)).Status.Should().BeNull();
    }

    private sealed class BodySizeFeature : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly { get; set; }

        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }

    private static BodySizeFeature RunSizeLimit(bool multipart, bool readOnly = false)
    {
        var http = Http(1000);
        var feature = new BodySizeFeature { IsReadOnly = readOnly };
        http.Features.Set<IHttpMaxRequestBodySizeFeature>(feature);
        var context = new ResourceExecutingContext(Action(http), [], []);
        new DataTransferRequestSizeLimitAttribute { Multipart = multipart }.OnResourceExecuting(context);
        return feature;
    }

    [Fact]
    public void SizeLimit_IsMaxImportFileBytes()
    {
        RunSizeLimit(multipart: false).MaxRequestBodySize.Should().Be(1000);
    }

    [Fact]
    public void SizeLimit_Multipart_Adds64KiB()
    {
        RunSizeLimit(multipart: true).MaxRequestBodySize.Should().Be(1000 + 65536);
    }

    [Fact]
    public void SizeLimit_ReadOnlyFeature_IsLeftAlone()
    {
        RunSizeLimit(multipart: false, readOnly: true).MaxRequestBodySize.Should().Be(30_000_000);
    }

    [Fact]
    public void SizeLimit_WithoutOptions_UsesTheDefault()
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        var feature = new BodySizeFeature();
        http.Features.Set<IHttpMaxRequestBodySizeFeature>(feature);

        new DataTransferRequestSizeLimitAttribute().OnResourceExecuting(new ResourceExecutingContext(Action(http), [], []));

        feature.MaxRequestBodySize.Should().Be(5242880);
    }
}
