using System.Reflection;
using System.Text.Json;
using Api.Controllers.Os;
using Blocks.Genesis;
using Configuration.DomainService.DataGateway.Services;
using DataGateway.DomainService.Gateway;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Api.Tests.Os.Controllers
{
    /// <summary>The availability call (data gateway batch spec §6.9, H10, C12).</summary>
    public class DataGatewayAtomicAvailabilityTests
    {
        private static DataGatewayController Controller() => new(Mock.Of<IDataGatewayConfigurationService>());

        private static async Task<string> BodyAsync(Mock<IGatewayTransactions> transactions)
        {
            var result = await Controller().GetAtomicBatchAvailability(transactions.Object, NullLogger<DataGatewayController>.Instance);
            var ok = result.Result.Should().BeOfType<OkObjectResult>().Subject;
            return JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        [Fact]
        public void IsAGet_ProtectedBySaveConfig_WithNoProjectPolicy()
        {
            var method = typeof(DataGatewayController).GetMethod(nameof(DataGatewayController.GetAtomicBatchAvailability))!;

            method.GetCustomAttribute<HttpGetAttribute>().Should().NotBeNull();
            method.GetCustomAttributes<ProtectedEndPointAttribute>().Select(a => a.ResourceName)
                .Should().Equal("blocks-os::datagateway::saveconfig");
            method.GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
                .Where(a => a is not ProtectedEndPointAttribute).Should().BeEmpty();
        }

        [Theory]
        [InlineData(AtomicBatchSupport.Available, "{\"availability\":\"available\"}")]
        [InlineData(AtomicBatchSupport.NotAvailable, "{\"availability\":\"not_available\"}")]
        public async Task DefiniteAnswer_IsReturned(AtomicBatchSupport support, string expected)
        {
            var transactions = new Mock<IGatewayTransactions>();
            transactions.Setup(t => t.CheckAtomicSupportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(support);

            (await BodyAsync(transactions)).Should().Be(expected);
        }

        [Fact]
        public async Task Unreachable_IsUnknown_WithoutExceptionOrSecretText()
        {
            var transactions = new Mock<IGatewayTransactions>();
            transactions.Setup(t => t.CheckAtomicSupportAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("server db.example.invalid with credential SECRET-VALUE-42 timed out"));

            var body = await BodyAsync(transactions);

            body.Should().Be("{\"availability\":\"unknown\"}");
            body.Should().NotContain("SECRET-VALUE-42").And.NotContain("example.invalid").And.NotContain("Timeout");
        }
    }
}
