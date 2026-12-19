using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Secrets;
using FluentAssertions;
using Moq;

namespace Api.Tests.Os.Controllers
{
    /// <summary>
    /// The read seal: a service secret's value never leaves through the HTTP API, for root callers too. Api and Both
    /// secrets read as before. The application's in-process reads (ISecretService) are not involved.
    /// </summary>
    public class SecretApiValueReaderTests
    {
        private readonly Mock<ISecretService> _service = new();
        private readonly Mock<ISecretRepository> _repository = new();
        private readonly Mock<ISecretAuthorizationService> _authorization = new();
        private readonly Mock<ISecretAuditService> _audit = new();

        private SecretApiValueReader Reader(bool isRoot = false)
        {
            _authorization.Setup(a => a.ResolveContext()).Returns(new SecretCallerContext
            {
                TenantId = "tenant-1", OrganizationId = "default", UserId = "user-1", Roles = [], IsRoot = isRoot, Impersonated = false,
            });
            return new SecretApiValueReader(_service.Object, _repository.Object, _authorization.Object, _audit.Object);
        }

        private void Stored(string id, string type) =>
            _repository.Setup(r => r.GetAsync("tenant-1", id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Secret { ItemId = id, TenantId = "tenant-1", Name = id, Type = type });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_service_secret_answers_not_found_is_audited_and_never_read(bool isRoot)
        {
            Stored("data-source", SecretTypes.Service);

            var read = () => Reader(isRoot).GetValueAsync("data-source");

            await read.Should().ThrowAsync<SecretNotFoundException>();
            _service.Verify(s => s.GetValueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            _audit.Verify(a => a.RecordAsync(
                It.IsAny<SecretCallerContext>(), SecretAuditActions.AccessDenied, It.Is<Secret>(x => x.ItemId == "data-source"),
                SecretAuditOutcomes.Denied, SecretAuditReasons.ServiceSecretApiRead, null, null, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(SecretTypes.Api)]
        [InlineData(SecretTypes.Both)]
        public async Task Api_and_both_secrets_read_as_before(string type)
        {
            Stored("s1", type);
            _service.Setup(s => s.GetValueAsync("s1", It.IsAny<CancellationToken>())).ReturnsAsync("value");

            (await Reader().GetValueAsync("s1")).Should().Be("value");
            _audit.Verify(a => a.RecordAsync(It.IsAny<SecretCallerContext>(), SecretAuditActions.AccessDenied, It.IsAny<Secret?>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task An_unknown_id_is_left_to_the_secret_service()
        {
            _service.Setup(s => s.GetValueAsync("nope", It.IsAny<CancellationToken>())).ThrowsAsync(new SecretNotFoundException("nope"));

            var read = () => Reader().GetValueAsync("nope");

            await read.Should().ThrowAsync<SecretNotFoundException>();
            _service.Verify(s => s.GetValueAsync("nope", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task One_service_secret_refuses_the_whole_batch()
        {
            Stored("a1", SecretTypes.Api);
            Stored("svc", SecretTypes.Service);

            var read = () => Reader().GetValuesAsync(new[] { "a1", "svc" });

            await read.Should().ThrowAsync<SecretNotFoundException>();
            _service.Verify(s => s.GetValuesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task A_batch_without_service_secrets_reads_as_before()
        {
            Stored("a1", SecretTypes.Api);
            Stored("b1", SecretTypes.Both);
            var values = new Dictionary<string, string> { ["a1"] = "x", ["b1"] = "y" };
            _service.Setup(s => s.GetValuesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync(values);

            (await Reader().GetValuesAsync(new[] { "a1", "b1" })).Should().BeEquivalentTo(values);
        }
    }
}
