using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The run list and run page are relayed to the blocks-functions service for the caller's own tenant only.</summary>
    public sealed class FunctionAppRunsServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string User = "u1";
        private readonly List<HttpRequestMessage> _seen = [];

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
        }

        private FunctionAppRunsService Service(Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new Handler(request =>
            {
                _seen.Add(request);
                return answer(request);
            })));
            var tokens = new Mock<IOsServiceTokenIssuer>();
            tokens.Setup(t => t.Issue(It.IsAny<string?>())).Returns("jwt");
            var options = Options.Create(new FunctionAppOptions { Service = new FunctionAppOptions.ServiceOptions { BaseUrl = "https://service.test" } });
            return new FunctionAppRunsService(new FunctionsServiceClient(factory.Object, tokens.Object, options, NullLogger<FunctionsServiceClient>.Instance));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        [Fact]
        public async Task List_AsksTheServiceForThatTenantOnly_WithTheFilters()
        {
            var service = Service(_ => Json(HttpStatusCode.OK, """{"runs":[{"requestId":"r1"}]}"""));

            var answer = await service.ListAsync(Tenant, User, new FunctionAppRunsQuery("orders", "error", Before: new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), Limit: 20));

            var url = _seen.Single().RequestUri!;
            url.AbsolutePath.Should().Be("/v1/tenants/TENANTA/runs");
            url.Query.Should().Contain("functionId=orders").And.Contain("status=error").And.Contain("limit=20").And.Contain("before=2026-01-02T03%3A04%3A05");
            answer!.Value.GetProperty("runs").GetArrayLength().Should().Be(1);
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(5_000, 200)]
        public async Task List_KeepsTheLimitInRange(int asked, int sent)
        {
            var service = Service(_ => Json(HttpStatusCode.OK, """{"runs":[]}"""));

            await service.ListAsync(Tenant, User, new FunctionAppRunsQuery(Limit: asked));

            _seen.Single().RequestUri!.Query.Should().Contain($"limit={sent}");
        }

        [Theory]
        [InlineData("../other", null)]
        [InlineData("orders", "maybe")]
        public async Task List_BadFilter_Answers400_WithoutCallingTheService(string functionId, string? status)
        {
            var service = Service(_ => Json(HttpStatusCode.OK, "{}"));

            var act = () => service.ListAsync(Tenant, User, new FunctionAppRunsQuery(functionId, status));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _seen.Should().BeEmpty();
        }

        [Fact]
        public async Task List_NoTenantInContext_Answers400_WithoutCallingTheService()
        {
            var service = Service(_ => Json(HttpStatusCode.OK, "{}"));

            var act = () => service.ListAsync(string.Empty, User, new FunctionAppRunsQuery());

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _seen.Should().BeEmpty();
        }

        [Theory]
        [InlineData("a/b")]
        [InlineData("a b")]
        [InlineData("")]
        public async Task Get_BadRequestId_Answers400_WithoutCallingTheService(string requestId)
        {
            var service = Service(_ => Json(HttpStatusCode.OK, "{}"));

            var act = () => service.GetAsync(Tenant, User, requestId);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _seen.Should().BeEmpty();
        }

        [Fact]
        public async Task Get_UnknownRun_KeepsTheServices404()
        {
            var service = Service(_ => Json(HttpStatusCode.NotFound, """{"code":"FN_NOT_FOUND","message":"No such run (runs are kept 90 days)."}"""));

            var act = () => service.GetAsync(Tenant, User, "r1");

            var error = (await act.Should().ThrowAsync<FunctionAppException>()).Which;
            error.StatusCode.Should().Be(404);
            error.Code.Should().Be("FN_NOT_FOUND");
            _seen.Single().RequestUri!.AbsolutePath.Should().Be("/v1/tenants/TENANTA/runs/r1");
        }

        [Fact]
        public async Task ServiceFailure_Answers503()
        {
            var service = Service(_ => Json(HttpStatusCode.InternalServerError, "{}"));

            var act = () => service.ListAsync(Tenant, User, new FunctionAppRunsQuery());

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(503);
        }
    }
}
