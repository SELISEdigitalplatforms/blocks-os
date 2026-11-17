using System.Net;
using System.Text;
using Api.Composition.Localization;
using Blocks.Distributed;
using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using Testcontainers.Redis;
using GlossaryModel = Localization.DomainService.Services.Glossary;

namespace Api.Tests.Localization;

/// <summary>
/// The Azure OpenAI cap (8) is shared by every replica: two <see cref="AssistantService"/> instances, each with its own
/// Redis connection and its own gate over <c>IDistributedSemaphore("localization:azure-openai", 8)</c>, never have more
/// than 8 calls in flight together (Testcontainers Redis).
/// </summary>
public sealed class AssistantConcurrencyTests : IAsyncLifetime
{
    private static readonly byte[] Salt = [1, 2, 3, 4, 5, 6, 7, 8];
    private const string EncryptionKey = "dummy-encryption-key";

    private readonly RedisContainer _redis = new RedisBuilder(ApiFactory.RedisImage).Build();
    private readonly List<ConnectionMultiplexer> _connections = [];

    public AssistantConcurrencyTests() => TestBlocksContext.Set("gate-tenant");

    public Task InitializeAsync() => _redis.StartAsync();

    public async Task DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await _redis.DisposeAsync();
    }

    /// <summary>Counts the Azure OpenAI calls in flight, across both services; each call takes a moment so callers overlap.</summary>
    private sealed class CountingHandler : HttpMessageHandler
    {
        private int _inFlight;
        public int MaxInFlight;
        public int Completed;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var now = Interlocked.Increment(ref _inFlight);
            int max;
            while (now > (max = Volatile.Read(ref MaxInFlight)) && Interlocked.CompareExchange(ref MaxInFlight, now, max) != max) { }
            await Task.Delay(150, cancellationToken);
            Interlocked.Decrement(ref _inFlight);
            Interlocked.Increment(ref Completed);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Speichern\"}}]}", Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task Twenty_concurrent_suggestions_across_two_service_instances_never_exceed_8_calls_in_flight()
    {
        var handler = new CountingHandler();
        var first = await NewServiceAsync(handler);
        var second = await NewServiceAsync(handler);

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? first : second).SuggestTranslation(Request(i))));

        results.Should().OnlyContain(r => r.Content == "Speichern");
        handler.Completed.Should().Be(20);
        handler.MaxInFlight.Should().BeLessThanOrEqualTo(8);
        handler.MaxInFlight.Should().BeGreaterThan(1, "the calls do overlap, up to the cap");
    }

    [Fact]
    public async Task The_cap_is_shared_not_per_instance()
    {
        // Each instance alone could run 8 (its own per-instance cap is lifted); together they must stay at 8, so one
        // instance sending all 20 is held to the same limit as two instances sending 10 each.
        var handler = new CountingHandler();
        var first = await NewServiceAsync(handler);
        var second = await NewServiceAsync(handler);

        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => (i < 12 ? first : second).SuggestTranslation(Request(i))));

        handler.MaxInFlight.Should().BeLessThanOrEqualTo(8);
    }

    [Fact]
    public async Task A_cancelled_caller_stops_waiting_for_a_permit()
    {
        var semaphore = await NewSemaphoreAsync();
        var gate = new DistributedAssistantConcurrencyGate(semaphore);
        var held = new List<IDisposable>();
        for (var i = 0; i < DistributedAssistantConcurrencyGate.Capacity; i++)
        {
            held.Add(await gate.EnterAsync());
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        var waiting = async () => await gate.EnterAsync(cancellation.Token);
        await waiting.Should().ThrowAsync<OperationCanceledException>();

        held.ForEach(slot => slot.Dispose());
    }

    private async Task<IDistributedSemaphore> NewSemaphoreAsync()
    {
        var options = ConfigurationOptions.Parse(_redis.GetConnectionString(), true);
        options.AbortOnConnectFail = false;
        var connection = await ConnectionMultiplexer.ConnectAsync(options);
        _connections.Add(connection);
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => connection.GetDatabase());
        return new RedisDistributedSemaphore(cache.Object, Options.Create(new DistributedOptions()), NullLogger<RedisDistributedSemaphore>.Instance);
    }

    private async Task<AssistantService> NewServiceAsync(HttpMessageHandler handler)
    {
        // The per-instance cap is lifted so that only the shared gate can hold calls back.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAIEndpoint"] = "https://test.cognitiveservices.azure.com/openai/deployments/x/chat/completions?api-version=2024-10-21",
            ["ChatGptTemperature"] = "0.1",
            [AssistantService.MaxConcurrencyKey] = "64",
            ["Salt:0"] = "1", ["Salt:1"] = "2", ["Salt:2"] = "3", ["Salt:3"] = "4",
            ["Salt:4"] = "5", ["Salt:5"] = "6", ["Salt:6"] = "7", ["Salt:7"] = "8",
        }).Build();
        var secret = new Mock<ILocalizationSecret>();
        secret.SetupGet(s => s.AzureAIEncryptionKey).Returns(EncryptionKey);
        secret.SetupGet(s => s.AzureOpenAIEncryptedSecret).Returns(Encrypt("sk-test", EncryptionKey, Salt));
        var glossaries = new Mock<IGlossaryRepository>();
        glossaries.Setup(g => g.GetGlobalAsync(It.IsAny<string>())).ReturnsAsync(new List<GlossaryModel>());
        var gate = new DistributedAssistantConcurrencyGate(await NewSemaphoreAsync());
        return new AssistantService(Mock.Of<ILogger<AssistantService>>(), config, new HttpClient(handler), secret.Object,
            glossaries.Object, null, null, gate);
    }

    private static SuggestLanguageRequest Request(int i) => new()
    {
        SourceText = $"Save {i}",
        CurrentLanguage = "English",
        CurrentLanguageCode = "en-US",
        DestinationLanguage = "German",
        DestinationLanguageCode = "de-DE",
    };

    private static string Encrypt(string plainText, string key, byte[] salt)
    {
        using var aes = System.Security.Cryptography.Aes.Create();
        var kdf = new System.Security.Cryptography.Rfc2898DeriveBytes(key, salt);
        aes.Key = kdf.GetBytes(aes.KeySize / 8);
        aes.IV = kdf.GetBytes(aes.BlockSize / 8);
        using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
        using var ms = new MemoryStream();
        using (var cs = new System.Security.Cryptography.CryptoStream(ms, encryptor, System.Security.Cryptography.CryptoStreamMode.Write))
        using (var sw = new StreamWriter(cs))
        {
            sw.Write(plainText);
        }

        return Convert.ToBase64String(ms.ToArray());
    }
}
