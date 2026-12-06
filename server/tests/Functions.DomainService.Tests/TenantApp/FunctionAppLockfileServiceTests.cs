using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Service;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The package lockfile of the next build (<c>PUT settings/lockfile</c>, used by the migration tool to keep old
    /// transitive versions): only npm v7+ lockfiles, compare-and-swap on the stored one's SHA-256, audited, never returned.
    /// </summary>
    public sealed class FunctionAppLockfileServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string Actor = "u1";
        private const string Lock = """{ "name": "fn-app", "lockfileVersion": 3, "requires": true, "packages": { "": { "dependencies": { "a": "1.0.0" } } } }""";
        private const string OtherLock = """{ "lockfileVersion": 3, "packages": {} }""";

        private readonly Mock<IFunctionAppLockfileRepository> _repo = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();

        private FunctionAppLockfileService Service() => new(_repo.Object, _audit.Object);

        private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        [Fact]
        public async Task Set_WithNothingStored_StoresIt_AuditsTheHash_AndReturnsOnlyTheHash()
        {
            _repo.Setup(r => r.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
            _repo.Setup(r => r.ReplaceAsync(Tenant, null, Lock, It.IsAny<CancellationToken>())).ReturnsAsync(true);

            var view = await Service().SetAsync(Tenant, Lock, null, Actor);

            view.Should().Be(new FunctionAppLockfileView(true, Sha(Lock)));
            _audit.Verify(a => a.WriteAsync(Tenant, "lockfile.set", Actor, It.Is<IReadOnlyDictionary<string, string>>(d => d["sha256"] == Sha(Lock)), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Set_WhenTheStoredLockfileIsNotTheExpectedOne_Is409_AndWritesNothing()
        {
            _repo.Setup(r => r.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(OtherLock);

            var act = () => Service().SetAsync(Tenant, Lock, null, Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(409);
            _repo.Verify(r => r.ReplaceAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Set_WhenAnotherWriterWinsBetweenReadAndWrite_Is409()
        {
            _repo.Setup(r => r.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(OtherLock);
            _repo.Setup(r => r.ReplaceAsync(Tenant, OtherLock, Lock, It.IsAny<CancellationToken>())).ReturnsAsync(false);

            var act = () => Service().SetAsync(Tenant, Lock, Sha(OtherLock), Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(409);
            _audit.Verify(a => a.WriteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IReadOnlyDictionary<string, string>?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Set_TheSameLockfileAgain_ChangesNothing()
        {
            _repo.Setup(r => r.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Lock);

            var view = await Service().SetAsync(Tenant, Lock, Sha(Lock), Actor);

            view.Sha256.Should().Be(Sha(Lock));
            _repo.Verify(r => r.ReplaceAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("""{ "lockfileVersion": 1, "dependencies": {} }""")]
        [InlineData("""{ "lockfileVersion": 3 }""")]
        [InlineData("""{ "lockfileVersion": "3", "packages": {} }""")]
        public async Task Set_SomethingThatIsNotAnNpmV7Lockfile_Is400(string lockfile)
        {
            var act = () => Service().SetAsync(Tenant, lockfile, null, Actor);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            _repo.Verify(r => r.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Set_OverTheLockfileLimitOrWithABadExpectedHash_Is400()
        {
            var big = "{\"lockfileVersion\":3,\"packages\":{},\"x\":\"" + new string('a', FunctionAppLockfileService.MaxLockfileChars) + "\"}";
            (await ((Func<Task>)(() => Service().SetAsync(Tenant, big, null, Actor))).Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
            (await ((Func<Task>)(() => Service().SetAsync(Tenant, Lock, "abc", Actor))).Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task Get_GivesSetAndTheHash_NeverTheContent()
        {
            _repo.Setup(r => r.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(Lock);
            (await Service().GetAsync(Tenant)).Should().Be(new FunctionAppLockfileView(true, Sha(Lock)));

            _repo.Setup(r => r.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
            (await Service().GetAsync(Tenant)).Should().Be(new FunctionAppLockfileView(false, null));
        }
    }
}
