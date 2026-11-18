using Blocks.Genesis;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.MailboxSync;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using FluentAssertions;
using Mail.DomainService.Shared.Enums;
using Moq;
using Logic.TestSupport;

namespace Workers.Tests.MailBoxSyncHost
{
    public class MailBoxSyncPollerTests
    {
        private sealed class TestWorker : MailBoxSyncPoller
        {
            public TestWorker(
                IMailBoxSyncRepository mailRepository,
                IMailBoxSyncService mailBoxSyncService,
                ILogger<MailBoxSyncPoller> logger,
                IConfiguration configuration)
                : base(mailRepository, LegacyRegistry(mailBoxSyncService), new AlwaysGrantedLock(), new NoInboundMailIndex(), logger, configuration)
            {
            }

            /// <summary>
            /// The real legacy pollers over the mocked sync service, so these tests still assert
            /// what the worker ultimately calls rather than that it consulted a registry.
            /// </summary>
            private static IInboundMailPollerRegistry LegacyRegistry(IMailBoxSyncService syncService) =>
                new InboundMailPollerRegistry(
                    [new AmazonSesImapPoller(syncService), new ZohoImapPoller(syncService)]);

            public Task RunAsync(CancellationToken token) => ExecuteAsync(token);
        }

        /// <summary>
        /// These tests are about the tenant and configuration loop, not the lock (MailBoxSyncLockTests prove that on
        /// a real Redis): every mailbox lock is granted at once.
        /// </summary>
        private sealed class AlwaysGrantedLock : Blocks.Distributed.IDistributedLock
        {
            public Task<Blocks.Distributed.ILockHandle?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct) =>
                Task.FromResult<Blocks.Distributed.ILockHandle?>(new Handle());

            private sealed class Handle : Blocks.Distributed.ILockHandle
            {
                public bool IsHeld => true;

                public Task<bool> ExtendAsync(TimeSpan ttl) => Task.FromResult(true);

                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
        }

        /// <summary>The index is proven on a real Mongo in InboundMailIndexTests; these tests have no database.</summary>
        private sealed class NoInboundMailIndex : IInboundMailIndex
        {
            public Task<InboundMailIndexState> EnsureAsync(string tenantId, CancellationToken cancellationToken) =>
                Task.FromResult(InboundMailIndexState.Present);
        }

        [Fact]
        public async Task ExecuteAsync_Should_Sync_Inbox_For_Tenants()
        {
            var mailRepository = new Mock<IMailBoxSyncRepository>();
            var syncService = new Mock<IMailBoxSyncService>();
            var logger = new Mock<ILogger<MailBoxSyncPoller>>();
            var tenant = CreateTenant();
            var config = new MailServerConfiguration { ItemId = "config-1", IsInbound = true };

            mailRepository.Setup(r => r.GetTenantsAsync()).ReturnsAsync(new List<Tenant> { tenant });
            mailRepository.Setup(r => r.GetImapConfigurationsAsync(tenant)).ReturnsAsync(new List<MailServerConfiguration> { config });

            using var cts = new CancellationTokenSource();
            syncService.Setup(s => s.SyncInboxAsync(config, tenant.TenantId, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    cts.Cancel();
                    return Task.CompletedTask;
                });

            var worker = new TestWorker(mailRepository.Object, syncService.Object, logger.Object, CreateConfig());
            await worker.RunAsync(cts.Token);

            syncService.Verify(s => s.SyncInboxAsync(config, tenant.TenantId, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ExecuteAsync_Should_Log_Error_When_Sync_Fails()
        {
            var mailRepository = new Mock<IMailBoxSyncRepository>();
            var syncService = new Mock<IMailBoxSyncService>();
            var logger = new Mock<ILogger<MailBoxSyncPoller>>();
            var tenant = CreateTenant();
            var config = new MailServerConfiguration { ItemId = "config-1", IsInbound = true };

            mailRepository.Setup(r => r.GetTenantsAsync()).ReturnsAsync(new List<Tenant> { tenant });
            mailRepository.Setup(r => r.GetImapConfigurationsAsync(tenant)).ReturnsAsync(new List<MailServerConfiguration> { config });

            using var cts = new CancellationTokenSource();
            syncService.Setup(s => s.SyncInboxAsync(config, tenant.TenantId, It.IsAny<CancellationToken>()))
                .Callback(() => cts.Cancel())
                .ThrowsAsync(new Exception("boom"));

            var worker = new TestWorker(mailRepository.Object, syncService.Object, logger.Object, CreateConfig());
            await worker.RunAsync(cts.Token);

            logger.Verify(
                x => x.Log(
                    LogLevel.Error,
                    It.IsAny<EventId>(),
                    It.IsAny<It.IsAnyType>(),
                    It.IsAny<Exception>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
                Times.Once);
        }

        [Fact]
        public async Task ExecuteAsync_ContinuesWithHealthyTenant_WhenAnotherPlacementCannotLoadConfigurations()
        {
            var mailRepository = new Mock<IMailBoxSyncRepository>();
            var syncService = new Mock<IMailBoxSyncService>();
            var logger = new Mock<ILogger<MailBoxSyncPoller>>();
            var unavailable = CreateTenant();
            unavailable.TenantId = "dev";
            var healthy = CreateTenant();
            healthy.TenantId = "other";
            var config = new MailServerConfiguration { ItemId = "other-config", IsInbound = true };
            mailRepository.Setup(r => r.GetTenantsAsync()).ReturnsAsync(new List<Tenant> { unavailable, healthy });
            mailRepository.Setup(r => r.GetImapConfigurationsAsync(unavailable)).ThrowsAsync(new TimeoutException());
            mailRepository.Setup(r => r.GetImapConfigurationsAsync(healthy)).ReturnsAsync(new List<MailServerConfiguration> { config });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            syncService.Setup(s => s.SyncInboxAsync(config, healthy.TenantId, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    cts.Cancel();
                    return Task.CompletedTask;
                });

            var worker = new TestWorker(mailRepository.Object, syncService.Object, logger.Object, CreateConfig());
            await worker.RunAsync(cts.Token);

            syncService.Verify(s => s.SyncInboxAsync(config, healthy.TenantId, It.IsAny<CancellationToken>()), Times.Once);
            logger.Verify(x => x.Log(LogLevel.Error, It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("dev")),
                It.IsAny<Exception>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Fact]
        public async Task ExecuteAsync_ACredentialFailure_IsLoggedWithoutTheReference_AndTheNextConfigurationStillSyncs()
        {
            // Q3, C4, C7 end to end: the worker logs the exception object it catches, so what the
            // sync service throws must not carry the reference id (a SecretNotFoundException's
            // message does).
            const string reference = "s-ref-worker-42";
            var mailRepository = new Mock<IMailBoxSyncRepository>();
            var logger = new CapturingLogger<MailBoxSyncPoller>();
            var tenant = CreateTenant();
            var referenced = new MailServerConfiguration
            {
                ItemId = "config-1", Provider = MailServiceProvider.Zoho, IsInbound = true, SenderUserName = "u",
                AccountPassword = "old-pass", AccountPasswordReference = reference, Host = "imap.zoho.com", Port = 993
            };
            var legacy = new MailServerConfiguration
            {
                ItemId = "config-2", Provider = MailServiceProvider.Zoho, IsInbound = true, SenderUserName = "u",
                AccountPassword = "legacy-pass", Host = "imap.zoho.com", Port = 993
            };
            mailRepository.Setup(r => r.GetTenantsAsync()).ReturnsAsync(new List<Tenant> { tenant });
            mailRepository.Setup(r => r.GetImapConfigurationsAsync(tenant)).ReturnsAsync(new List<MailServerConfiguration> { referenced, legacy });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var inbox = new Mock<IImapFolderWrapper>();
            inbox.SetupGet(i => i.Count).Returns(0);
            var client = new Mock<IImapClientWrapper>();
            client.SetupGet(c => c.Inbox).Returns(inbox.Object);
            client.Setup(c => c.AuthenticateAsync("u", "legacy-pass")).Callback(() => cts.Cancel()).Returns(Task.CompletedTask);
            var factory = new Mock<IImapClientFactory>();
            factory.Setup(f => f.Create()).Returns(client.Object);
            var syncService = new global::Mail.DomainService.MailboxSync.MailBoxSyncService(
                mailRepository.Object, Mock.Of<IMessageClient>(), factory.Object,
                MailSecretsTestDoubles.PasswordResolver(
                    MailSecretsTestDoubles.Throwing(reference, new Blocks.Secrets.SecretNotFoundException(reference))));

            var worker = new TestWorker(mailRepository.Object, syncService, logger, CreateConfig());
            await worker.RunAsync(cts.Token);

            client.Verify(c => c.AuthenticateAsync("u", "legacy-pass"), Times.Once);
            client.Verify(c => c.AuthenticateAsync("u", "old-pass"), Times.Never);
            logger.Lines.Should().Contain(l => l.Contains("config-1", StringComparison.Ordinal)
                                               && l.Contains(nameof(global::Mail.DomainService.Mails.MailCredentialException), StringComparison.Ordinal));
            logger.All.Should().NotContain(reference).And.NotContain("old-pass").And.NotContain("legacy-pass");
        }

        private static Tenant CreateTenant()
        {
            return new Tenant
            {
                TenantId = "tenant-1",
                IsDisabled = false,
                DbConnectionString = "mongodb://localhost/test",
                JwtTokenParameters = new JwtTokenParameters
                {
                    PrivateCertificatePassword = "pass",
                    IssueDate = DateTime.UtcNow
                }
            };
        }

        private static IConfiguration CreateConfig()
        {
            return new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MailBoxSync:PollIntervalSeconds"] = "1"
                })
                .Build();
        }
    }
}
