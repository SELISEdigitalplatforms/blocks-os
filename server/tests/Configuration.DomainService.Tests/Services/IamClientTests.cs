using System.Text.Json;
using Blocks.Genesis;
using Configuration.DomainService.Integration.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Moq;

namespace Configuration.DomainService.Tests.Services
{
    /// <summary>
    /// The role lookup of an integration setup. IAM's role search is plain text that matches part of a name or
    /// description, so a pattern sent as the search finds nothing and the setup would create a duplicate role.
    /// </summary>
    public class IamClientTests
    {
        private readonly List<JsonElement> _bodies = [];

        /// <summary>IAM answers a slug lookup with no role, and a search with <paramref name="found"/>.</summary>
        private IamClient Client(params string[] found)
        {
            var roles = found.Select((name, i) => new { itemId = $"r{i}", name, slug = $"slug-{i}" });
            var http = new Mock<IHttpService>();
            http.Setup(h => h.Post<It.IsAnyType>(It.IsAny<object>(), It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>(), It.IsAny<int?>()))
                .Returns(new InvocationFunc(call =>
                {
                    var body = JsonSerializer.SerializeToElement(call.Arguments[0]);
                    _bodies.Add(body);
                    var isSearch = body.GetProperty("filter").TryGetProperty("search", out _);
                    var json = JsonSerializer.Serialize(new { data = isSearch ? roles : [] });
                    return typeof(IamClientTests).GetMethod(nameof(Answer), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                        .MakeGenericMethod(call.Method.GetGenericArguments()[0]).Invoke(null, [json])!;
                }));
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://iam.test" })
                .Build();
            return new IamClient(http.Object, new HttpContextAccessor(), configuration);
        }

        private static Task<(T, string)> Answer<T>(string json) => Task.FromResult((JsonSerializer.Deserialize<T>(json)!, string.Empty));

        [Theory]
        [InlineData("Cloud User")]
        [InlineData("Sales (Q3)")]
        public async Task FindRoleAsync_SendsTheNameAsPlainText_AndPicksTheExactName(string name)
        {
            var role = await Client($"{name} admin", name.ToUpperInvariant()).FindRoleAsync("missing-slug", $" {name} ");

            role!.ItemId.Should().Be("r1");
            _bodies.Should().HaveCount(2);
            _bodies[1].GetProperty("filter").GetProperty("search").GetString().Should().Be(name);
            _bodies[1].GetProperty("pageSize").GetInt32().Should().Be(100);
        }

        [Fact]
        public async Task FindRoleAsync_ReturnsNothing_WhenOnlyPartOfANameMatches()
        {
            (await Client("Cloud User admin").FindRoleAsync("missing-slug", "Cloud User")).Should().BeNull();
        }
    }
}
