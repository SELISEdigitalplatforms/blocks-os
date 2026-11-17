using System.Net;
using System.Text;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Localization.DomainService.Tests.Shared;
using GlossaryModel = Localization.DomainService.Services.Glossary;

namespace Localization.DomainService.Tests.Services.Assistant
{
    /// <summary>The cap on Azure OpenAI calls in flight goes through IAssistantConcurrencyGate.</summary>
    public class AssistantConcurrencyTests
    {
        private static readonly byte[] Salt = { 1, 2, 3, 4, 5, 6, 7, 8 };
        private const string EncryptionKey = "dummy-encryption-key";

        public AssistantConcurrencyTests() => TestBlocksContext.Set("gate-tenant");

        /// <summary>Counts the Azure OpenAI calls in flight; each call takes a moment so callers overlap.</summary>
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
                await Task.Delay(40, cancellationToken);
                Interlocked.Decrement(ref _inFlight);
                Interlocked.Increment(ref Completed);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Speichern\"}}]}", Encoding.UTF8, "application/json")
                };
            }
        }

        private sealed class ThrowingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                throw new HttpRequestException("boom");
        }

        private static string Encrypt(string plainText, string key, byte[] salt)
        {
            using var aes = System.Security.Cryptography.Aes.Create();
            var kdf = new System.Security.Cryptography.Rfc2898DeriveBytes(key, salt);
            aes.Key = kdf.GetBytes(aes.KeySize / 8);
            aes.IV = kdf.GetBytes(aes.BlockSize / 8);
            using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
            using var ms = new MemoryStream();
            using (var cs = new System.Security.Cryptography.CryptoStream(ms, encryptor, System.Security.Cryptography.CryptoStreamMode.Write))
            using (var sw = new StreamWriter(cs)) { sw.Write(plainText); }
            return Convert.ToBase64String(ms.ToArray());
        }

        private static AssistantService NewService(HttpMessageHandler handler, IAssistantConcurrencyGate? gate)
        {
            // The per-instance cap is lifted so that only the gate can hold calls back.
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
            return new AssistantService(Mock.Of<ILogger<AssistantService>>(), config, new HttpClient(handler), secret.Object,
                glossaries.Object, null, null, gate);
        }

        private static SuggestLanguageRequest Request(int i) => new()
        {
            SourceText = $"Save {i}",
            CurrentLanguage = "English",
            CurrentLanguageCode = "en-US",
            DestinationLanguage = "German",
            DestinationLanguageCode = "de-DE"
        };

        [Fact]
        public async Task With_the_default_gate_20_concurrent_suggestions_never_exceed_8_calls_in_flight()
        {
            var handler = new CountingHandler();
            var service = NewService(handler, gate: null);

            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => service.SuggestTranslation(Request(i))));

            results.Should().OnlyContain(r => r.Content == "Speichern");
            handler.Completed.Should().Be(20);
            handler.MaxInFlight.Should().BeLessThanOrEqualTo(8);
            handler.MaxInFlight.Should().BeGreaterThan(1, "the calls do overlap, up to the cap");
        }

        [Fact]
        public async Task A_gate_shared_by_two_instances_caps_their_calls_together()
        {
            var handler = new CountingHandler();
            var gate = new SemaphoreAssistantConcurrencyGate(3);
            var first = NewService(handler, gate);
            var second = NewService(handler, gate);

            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? first : second).SuggestTranslation(Request(i))));

            handler.Completed.Should().Be(20);
            handler.MaxInFlight.Should().BeLessThanOrEqualTo(3);
        }

        [Fact]
        public async Task The_slot_is_released_when_the_call_fails()
        {
            var gate = new SemaphoreAssistantConcurrencyGate(1);
            var service = NewService(new ThrowingHandler(), gate);

            await service.SuggestTranslation(Request(1));
            await service.SuggestTranslation(Request(2));

            using var slot = await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }

        [Fact]
        public void The_default_gate_allows_8_and_rejects_a_non_positive_size()
        {
            new SemaphoreAssistantConcurrencyGate().Capacity.Should().Be(8);
            FluentActions.Invoking(() => new SemaphoreAssistantConcurrencyGate(0)).Should().Throw<ArgumentOutOfRangeException>();
        }
    }
}
