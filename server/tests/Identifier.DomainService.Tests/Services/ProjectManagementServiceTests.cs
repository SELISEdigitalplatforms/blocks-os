using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using Identifier.DomainService.Certificate;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Entities;
using Identifier.DomainService.Shared.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;
using StorageDriver;
using DomainService.Storage;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Blocks.TestSupport;
using Blocks.Genesis.Entities.Os;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// A minimal loopback HTTP server for tests exercising the certificate upload's provider PUT,
    /// which builds its own <see cref="System.Net.Http.HttpClient"/> internally rather than taking
    /// an injectable factory - so the only way to observe the PUT's outcome is to actually receive it.
    /// </summary>
    internal sealed class TestHttpServer : System.IDisposable
    {
        private readonly System.Net.HttpListener _listener;
        private readonly Task _acceptLoop;

        public string Url { get; }

        public TestHttpServer(System.Net.HttpStatusCode respondWith)
        {
            var port = GetFreeTcpPort();
            Url = $"http://127.0.0.1:{port}/upload";
            _listener = new System.Net.HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();

            _acceptLoop = Task.Run(async () =>
            {
                try
                {
                    var context = await _listener.GetContextAsync();
                    context.Response.StatusCode = (int)respondWith;
                    context.Response.Close();
                }
                catch (System.Net.HttpListenerException)
                {
                    // Listener stopped while awaiting a request - fine, the test is tearing down.
                }
                catch (System.ObjectDisposedException)
                {
                    // Same as above.
                }
            });
        }

        private static int GetFreeTcpPort()
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        public void Dispose()
        {
            _listener.Stop();
            _listener.Close();
        }
    }

    public partial class ProjectManagementServiceTests
    {
        private readonly Mock<IProjectRepository> _repo = new();
        private const string MainConnection = "mongodb://localhost";
        private readonly Mock<IBlocksSecret> _blocksSecret = new();
        private readonly Mock<IMessageClient> _messageClient = new();
        private readonly Mock<IStorageDriverService> _storage = new();
        private readonly Mock<ITenants> _tenants = new();
        private readonly Mock<ICertificateManager> _certManager = new();
        private readonly Mock<IEncodingService> _encoding = new();
        private readonly Mock<ICacheClient> _cache = new();
        private readonly Mock<IRepositoryDomainUsage> _domainUsage = new();
        private readonly IConfiguration _configuration;

        public ProjectManagementServiceTests()
        {
            _configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "KbtclIdentifier", ".blocks.dev" },
                    { "IamDomain", "https://iam.blocks.dev" },
                    { "IamCookieDomain", "blocks.dev" },
                    { "CertificateStorageType", "Azure" },
                    // Required for project create after #606 — without it SaveProjectAsync fails closed.
                    { "FrontendRuntime:BLOCKS_IAM_BASE_URL", "https://dev-iam.blocksdevelopers.com" }
                })
                .Build();

            _blocksSecret.SetupGet(s => s.DatabaseConnectionString).Returns(MainConnection);
            _encoding.Setup(e => e.EncodeToBase26Async(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
                     .ReturnsAsync("abcde");
            // No repository uses any domain unless a test says otherwise.
            _domainUsage.Setup(u => u.GetUsageAsync(It.IsAny<string>(), It.IsAny<string>()))
                        .ReturnsAsync(new RepositoryDomainUsageResult(Checked: true, InUse: false, RepoName: null));
        }

        private ProjectManagementService Service(IConfiguration? configuration = null, ITenantDbConnectionProtector? connectionProtector = null) => new(
            _repo.Object, _blocksSecret.Object, _messageClient.Object, configuration ?? _configuration,
            _storage.Object, _tenants.Object, _certManager.Object, _encoding.Object, _cache.Object,
            new CryptoService(),
            HttpFactoryStub.Unreachable(),
            connectionProtector ?? Blocks.TestSupport.TestTenantDbKeys.NoKey(),
            _domainUsage.Object);

        // The environment's CNAME label, which the shared API host is built from.
        private static IConfiguration WithCnameRecordDomain(string label) =>
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { { "CnameRecordDomain", label } })
                .Build();

        [Theory]
        [InlineData("starter", "starter")]
        [InlineData(" growth ", "growth")]
        [InlineData(null, null)]
        [InlineData("Bad Plan", null)]
        public async Task SaveProjectAsync_NewGroup_KeepsTheChosenBillingPlanWithTheGroup(string? chosen, string? kept)
        {
            using var _ = new BlocksTestContext();
            TenantAsset? asset = null;
            _repo.Setup(r => r.UpdateTenantAssetAsync(It.IsAny<TenantAsset>()))
                 .Callback<TenantAsset>(a => asset = a)
                 .Returns(Task.CompletedTask);
            var request = new CreateProjectRequest
            {
                Name = "Proj",
                BillingPlanCode = chosen,
                applicationContexts = new List<ApplicationContext>
                {
                    new() { Environment = "dev", Domain = "https://dev.example.com" }
                }
            };

            var response = await Service().SaveProjectAsync(request);

            response.IsSuccess.Should().BeTrue();
            asset!.BillingPlanCode.Should().Be(kept);
        }

        [Fact]
        public async Task SaveProjectAsync_NewGroup_InsertsProjectsAndReturnsGroupId()
        {
            using var _ = new BlocksTestContext();
            var request = new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = new List<ApplicationContext>
                {
                    new() { Environment = "dev", Domain = "https://dev.example.com" }
                }
            };

            var response = await Service().SaveProjectAsync(request);

            response.IsSuccess.Should().BeTrue();
            response.TenantGroupId.Should().NotBeNullOrEmpty();
            _repo.Verify(r => r.UpdateTenantAssetAsync(It.IsAny<TenantAsset>()), Times.Once);
            _repo.Verify(r => r.InsertProjectAsync(It.IsAny<Tenant>()), Times.Once);
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<Tenant>>()), Times.Once);
        }

        // The new tenant is written to the root DB and queued for the worker: both must carry the encrypted string.
        [Fact]
        public async Task SaveProjectAsync_WithKey_StoresAndQueuesEncryptedConnection()
        {
            using var _ = new BlocksTestContext();
            Tenant? inserted = null;
            Tenant? queued = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>())).Callback<Tenant>(t => inserted = t).Returns(Task.CompletedTask);
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<Tenant>>()))
                .Callback<ConsumerMessage<Tenant>>(m => queued = m.Payload).Returns(Task.CompletedTask);
            var request = new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = new List<ApplicationContext> { new() { Environment = "dev", Domain = "https://dev.example.com" } }
            };

            var response = await Service(connectionProtector: Blocks.TestSupport.TestTenantDbKeys.Protector()).SaveProjectAsync(request);

            response.IsSuccess.Should().BeTrue();
            inserted!.DbConnectionString.Should().StartWith("enc:v1:t1:");
            queued!.DbConnectionString.Should().Be(inserted.DbConnectionString);
            Blocks.TestSupport.TestTenantDbKeys.Protector().Decrypt(inserted.TenantId, inserted.DbConnectionString)
                .Should().Be(MainConnection, "dev falls back to the main connection here");
        }

        // Before the key is configured (rollout), a new tenant is stored exactly as before.
        [Fact]
        public async Task SaveProjectAsync_NoKey_StoresPlainConnection()
        {
            using var _ = new BlocksTestContext();
            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>())).Callback<Tenant>(t => inserted = t).Returns(Task.CompletedTask);
            var request = new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = new List<ApplicationContext> { new() { Environment = "dev", Domain = "https://dev.example.com" } }
            };

            await Service().SaveProjectAsync(request);

            inserted!.DbConnectionString.Should().Be(MainConnection);
        }

        /// <summary>A token without a user name left the creator row's e-mail empty: it is read from the user record by user id.</summary>
        [Fact]
        public async Task SaveProjectAsync_NewGroup_TakesTheCreatorsEmailFromTheUserRecord()
        {
            using var _ = new BlocksTestContext(userId: "creator-1", userName: "");
            _repo.Setup(r => r.GetUserEmailAsync("creator-1")).ReturnsAsync("creator@blocks.com");
            var written = new List<ProjectPeople>();
            _repo.Setup(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()))
                 .Callback<ProjectPeople>(written.Add)
                 .Returns(Task.CompletedTask);

            await Service().SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = new List<ApplicationContext> { new() { Environment = "dev", Domain = "https://dev.example.com" } }
            });

            written.Should().ContainSingle().Which.Email.Should().Be("creator@blocks.com");
        }

        [Fact]
        public async Task SaveProjectAsync_NewGroup_RecordsTheCreatorBeforeQueueingTheProject()
        {
            // Provisioning is asynchronous, so the creator row used to be written only once the
            // worker picked the project up. Until it did, the group had environments and no
            // owner, and every [ProjectPolicy(OwnerOnly)] endpoint refused the person who had
            // just created it -- adding an environment and deleting the project among them.
            using var _ = new BlocksTestContext(userId: "creator-1", userName: "creator@blocks.com");

            var written = new List<ProjectPeople>();
            _repo.Setup(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()))
                 .Callback<ProjectPeople>(written.Add)
                 .Returns(Task.CompletedTask);

            var request = new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = new List<ApplicationContext>
                {
                    new() { Environment = "dev", Domain = "https://dev.example.com" },
                    new() { Environment = "prod", Domain = "https://example.com" }
                }
            };

            await Service().SaveProjectAsync(request);

            // One per environment, so ownership survives any single environment being disabled.
            written.Should().HaveCount(2);
            written.Should().OnlyContain(row => row.IsCreator
                                                && row.UserId == "creator-1"
                                                && row.Email == "creator@blocks.com"
                                                && row.IsInvitationConfirmed);
            written.Select(row => row.TenantId).Should().OnlyHaveUniqueItems();
        }

        [Fact]
        public async Task SaveProjectAsync_ExistingGroup_DoesNotStampTheCallerAsOwner()
        {
            // Appending an environment must leave ownership where it is. Stamping the caller
            // here would hand the whole group to anyone who could add an environment to it.
            using var _ = new BlocksTestContext(userId: "not-the-owner");
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("existing-group"))
                 .ReturnsAsync(new TenantAsset { Resources = new List<Resource>() });

            var request = new CreateProjectRequest
            {
                Name = "Proj",
                TenantGroupId = "existing-group",
                applicationContexts = new List<ApplicationContext>
                {
                    new() { Environment = "test", Domain = "https://test.example.com" }
                }
            };

            await Service().SaveProjectAsync(request);

            _repo.Verify(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()), Times.Never);
        }

        [Fact]
        public async Task SaveProjectAsync_ExistingGroup_LoadsAssetsInsteadOfCreating()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("existing-group"))
                 .ReturnsAsync(new TenantAsset { Resources = new List<Resource>() });

            var request = new CreateProjectRequest
            {
                Name = "Proj",
                TenantGroupId = "existing-group",
                applicationContexts = new List<ApplicationContext>
                {
                    new() { Environment = "test", Domain = "https://test.example.com" }
                }
            };

            var response = await Service().SaveProjectAsync(request);

            response.TenantGroupId.Should().Be("existing-group");
            _repo.Verify(r => r.UpdateTenantAssetAsync(It.IsAny<TenantAsset>()), Times.Never);
            _repo.Verify(r => r.GetTenantAssetByGroupIdAsync("existing-group"), Times.Once);
        }

        [Fact]
        public async Task GetProjectStatusAsync_UnfinishedTracer_ReturnsItsSuccessFlag()
        {
            _repo.Setup(r => r.GetUnfinishedProjectByIdAsync("p1"))
                 .ReturnsAsync(new ProjectStatusTracer { ProjectId = "p1", IsProjectCreationSuccess = true });

            (await Service().GetProjectStatusAsync("p1")).Should().BeTrue();
        }

        [Fact]
        public async Task GetProjectStatusAsync_NoTracerButTenantExists_ReturnsTrue()
        {
            _repo.Setup(r => r.GetUnfinishedProjectByIdAsync("p1")).ReturnsAsync((ProjectStatusTracer?)null);
            _repo.Setup(r => r.GetByIdAsync("p1")).ReturnsAsync(new Tenant
            {
                DbConnectionString = "x",
                JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "p" }
            });

            (await Service().GetProjectStatusAsync("p1")).Should().BeTrue();
        }

        [Fact]
        public async Task GetProjectStatusAsync_NoTracerNoTenant_ReturnsTrue()
        {
            _repo.Setup(r => r.GetUnfinishedProjectByIdAsync("p1")).ReturnsAsync((ProjectStatusTracer?)null);
            _repo.Setup(r => r.GetByIdAsync("p1")).ReturnsAsync((Tenant?)null);

            (await Service().GetProjectStatusAsync("p1")).Should().BeTrue();
        }

        [Fact]
        public async Task GetAllAsync_DelegatesToRepository()
        {
            var expected = new List<GroupedProjectsDto> { new() { TenantGroupId = "g1" } };
            _repo.Setup(r => r.GetAllByLastModifiedDateAsync(It.IsAny<GetProjectsRequest>())).ReturnsAsync(expected);

            var result = await Service().GetAllAsync(new GetProjectsRequest());

            result.Should().BeSameAs(expected);
        }

        [Fact]
        public async Task RestoreProjectAsync_ConfiguresProjectAndMarksSuccess()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            _repo.Setup(r => r.GetByIdAsync("p1")).ReturnsAsync(NewTenantForConfigure());
            _repo.Setup(r => r.GetUnfinishedProjectByIdAsync("p1")).ReturnsAsync((ProjectStatusTracer?)null);

            var response = await Service().RestoreProjectAsync(new RestoreProjectRequest { ItemId = "p1" });

            response.IsSuccess.Should().BeTrue();
            _repo.Verify(r => r.SaveStatusTracerAsync(It.Is<ProjectStatusTracer>(t => t.IsProjectCreationSuccess)), Times.Once);
        }

        [Fact]
        public async Task RestoreProjectAsync_WithExistingTracer_ReusesItAndMarksSuccess()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            var existing = new ProjectStatusTracer { ProjectId = "p1", InsertedIntoProjectPeople = true };
            _repo.Setup(r => r.GetByIdAsync("p1")).ReturnsAsync(NewTenantForConfigure());
            _repo.Setup(r => r.GetUnfinishedProjectByIdAsync("p1")).ReturnsAsync(existing);

            var response = await Service().RestoreProjectAsync(new RestoreProjectRequest { ItemId = "p1" });

            response.IsSuccess.Should().BeTrue();
            _repo.Verify(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()), Times.Never);
        }

        // The console's Restore runs setup on an authenticated request. Setup stores the project's secrets inside
        // ExecuteInContext(project tenant); without a pinned context Genesis kept the request's (root) identity there,
        // and the secrets landed in the root SecretStore. Test mode stays off on purpose: it hides the request from
        // GetContext, which is how this went unnoticed.
        [Fact]
        public async Task RestoreProjectAsync_OnAuthenticatedRequest_SetupSwitchesToTheProjectTenant()
        {
            using var request = new AuthenticatedRequestScope(tenantId: "root-tenant", userId: "console-user");
            SetupCertificatePipeline();
            _repo.Setup(r => r.GetByIdAsync("p1")).ReturnsAsync(NewTenantForConfigure());
            _repo.Setup(r => r.GetUnfinishedProjectByIdAsync("p1")).ReturnsAsync((ProjectStatusTracer?)null);
            string? callerInSetup = null;
            string? tenantInSwitch = null;
            _repo.Setup(r => r.CreateDefaultConfigurationAsync(It.IsAny<ProjectStatusTracer>(), It.IsAny<Tenant>()))
                 .Returns(() =>
                 {
                     callerInSetup = BlocksContext.GetContext()?.UserId;
                     tenantInSwitch = BlocksContext.ExecuteInContext(ServiceContextOf("t1"), () => BlocksContext.GetContext()?.TenantId);
                     return Task.CompletedTask;
                 });

            var response = await Service().RestoreProjectAsync(new RestoreProjectRequest { ItemId = "p1" });

            response.IsSuccess.Should().BeTrue();
            tenantInSwitch.Should().Be("t1");
            callerInSetup.Should().Be("console-user", "outside a switch setup still runs as the caller");
        }

        private static BlocksContext ServiceContextOf(string tenantId) => BlocksContext.Create(
            tenantId: tenantId,
            roles: new List<string>(),
            userId: "service",
            isAuthenticated: true,
            requestUri: string.Empty,
            organizationId: "default",
            expireOn: System.DateTime.UtcNow.AddMinutes(5),
            email: string.Empty,
            permissions: new List<string>(),
            userName: "service",
            phoneNumber: string.Empty,
            displayName: "service",
            oauthToken: string.Empty,
            originalTenantId: tenantId);

        /// <summary>
        /// An authenticated console request as Genesis sees it: test mode off, an HttpContext with the caller's claims.
        /// The accessor keeps the HttpContext in an AsyncLocal, so only this test's flow sees the request.
        /// </summary>
        private sealed class AuthenticatedRequestScope : System.IDisposable
        {
            private readonly Microsoft.AspNetCore.Http.IHttpContextAccessor? _previousAccessor;
            private readonly Microsoft.AspNetCore.Http.HttpContextAccessor _accessor;

            public AuthenticatedRequestScope(string tenantId, string userId)
            {
                BlocksContext.IsTestMode = false;
                BlocksContext.SetContext(null);
                var identity = new System.Security.Claims.ClaimsIdentity(
                    new[]
                    {
                        new System.Security.Claims.Claim(BlocksContext.TENANT_ID_CLAIM, tenantId),
                        new System.Security.Claims.Claim(BlocksContext.USER_ID_CLAIM, userId)
                    },
                    authenticationType: "Bearer");
                var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = new System.Security.Claims.ClaimsPrincipal(identity) };
                httpContext.Request.Headers[BlocksConstants.BlocksKey] = tenantId;

                _previousAccessor = BlocksHttpContextAccessor.Instance;
                _accessor = new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = httpContext };
                BlocksHttpContextAccessor.Instance = _accessor;
            }

            public void Dispose()
            {
                _accessor.HttpContext = null;
                BlocksHttpContextAccessor.Instance = _previousAccessor;
                BlocksContext.SetContext(null);
            }
        }

        [Fact]
        public async Task GetAsync_WithBlocksGuid_BuildsTenantSlug()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantGroupId = "grp",
                Environment = "dev",
                Name = "Proj",
                IsThirdPartyJwtEnabled = true,
                Applications = new List<Applications> { new() { CookieDomain = "example.com", IsDomainVerified = true } }
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _repo.Setup(r => r.GetBlocksGuidAsync("grp")).ReturnsAsync(new BlocksGuid { EncodedValue = "xyz" });

            var response = await Service().GetAsync();

            response.Data.Name.Should().Be("Proj");
            response.Data.TenantSlug.Should().Be("dxyz"); // env 'dev' => 'd' + encoded
            response.Data.IsDomainVerified.Should().BeTrue();
            response.Data.IsThirdPartyJwtEnabled.Should().BeTrue();
        }

        [Fact]
        public async Task GetAsync_WithoutBlocksGuid_EmptySlug()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantGroupId = "grp",
                Environment = "dev",
                Name = "Proj",
                Applications = new List<Applications>()
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _repo.Setup(r => r.GetBlocksGuidAsync("grp")).ReturnsAsync((BlocksGuid?)null);

            var response = await Service().GetAsync();

            response.Data.TenantSlug.Should().BeEmpty();
        }

        [Fact]
        public async Task UpdateProjectAsync_ProjectNotFound_ReturnsError()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync((Tenant?)null);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest { Action = ApplicationAction.Add });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("project_not_found");
        }

        [Fact]
        public async Task UpdateProjectAsync_AddNewApplication_Succeeds()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" }, TenantId = "t1", Applications = new List<Applications>() };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Add,
                Application = new Application { Domain = "https://new.example.com", CookieDomain = "example.com" }
            });

            response.IsSuccess.Should().BeTrue();
            tenant.Applications.Should().ContainSingle();
            _repo.Verify(r => r.UpdateProjectAsync(tenant), Times.Once);
        }

        [Fact]
        public async Task UpdateProjectAsync_AddDuplicateDomain_ReturnsError()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                Applications = new List<Applications> { new() { Domain = "https://dup.example.com" } }
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Add,
                Application = new Application { Domain = "dup.example.com" } // normalizes to same
            });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("duplicate_domain");
        }

        [Fact]
        public async Task UpdateProjectAsync_EditMissingApplication_ReturnsError()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" }, TenantId = "t1", Applications = new List<Applications>() };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = "https://missing.example.com",
                Application = new Application { Domain = "https://x.example.com" }
            });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("application_not_found");
        }

        [Fact]
        public async Task UpdateProjectAsync_EditExistingApplication_Succeeds()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                Applications = new List<Applications> { new() { Domain = "https://old.example.com" } }
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = "https://old.example.com",
                Application = new Application { Domain = "https://new.example.com", CookieDomain = "example.com" }
            });

            response.IsSuccess.Should().BeTrue();
            tenant.Applications[0].Domain.Should().Be("https://new.example.com");
        }

        [Theory]
        [InlineData(ApplicationAction.Add, null)]
        [InlineData(ApplicationAction.Edit, "https://old.example.com")]
        public async Task UpdateProjectAsync_DomainOfAnotherProject_IsRefused_AndNothingIsSaved(ApplicationAction action, string? currentDomain)
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                Applications = new List<Applications> { new() { Domain = "https://old.example.com" } }
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _repo.Setup(r => r.IsCustomDomainVerifiedByAnotherProjectAsync("taken.example.com", "t1")).ReturnsAsync(true);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = action,
                ApplicationDomain = currentDomain,
                Application = new Application { Domain = "https://Taken.example.com/", CookieDomain = "example.com" }
            });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("domain_in_use");
            tenant.Applications.Should().ContainSingle().Which.Domain.Should().Be("https://old.example.com");
            _repo.Verify(r => r.UpdateProjectAsync(It.IsAny<Tenant>()), Times.Never);
        }

        // Genesis drops the port and the path when it finds a tenant by domain, so these are the taken host.
        [Theory]
        [InlineData("https://taken.example.com:443", "example.com:443")]
        [InlineData("https://taken.example.com/app", "taken.example.com/app")]
        public async Task UpdateProjectAsync_DomainOfAnotherProjectWithAPortOrPath_IsRefused(string domain, string cookieDomain)
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                Applications = new List<Applications>()
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _repo.Setup(r => r.IsCustomDomainVerifiedByAnotherProjectAsync("taken.example.com", "t1")).ReturnsAsync(true);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Add,
                Application = new Application { Domain = domain, CookieDomain = cookieDomain }
            });

            response.Errors.Should().ContainKey("domain_in_use");
            tenant.Applications.Should().BeEmpty();
            _repo.Verify(r => r.UpdateProjectAsync(It.IsAny<Tenant>()), Times.Never);
        }

        [Fact]
        public async Task UpdateProjectAsync_EditKeepingTheSameDomain_DoesNotCheckOtherProjects()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                Applications = new List<Applications> { new() { Domain = "https://shared.example.com" } }
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _repo.Setup(r => r.IsCustomDomainVerifiedByAnotherProjectAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = "https://shared.example.com",
                Application = new Application { Domain = "https://shared.example.com", CookieDomain = "new.example.com" }
            });

            response.IsSuccess.Should().BeTrue();
            _repo.Verify(r => r.IsCustomDomainVerifiedByAnotherProjectAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteApplication_Succeeds()
        {
            using var _ = new BlocksTestContext();
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                Applications = new List<Applications> { new() { Domain = "https://del.example.com" } }
            };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Delete,
                ApplicationDomain = "https://del.example.com"
            });

            response.IsSuccess.Should().BeTrue();
            tenant.Applications.Should().BeEmpty();
        }

        private static Tenant TenantWith(params Applications[] applications) => new()
        {
            DbConnectionString = "mongodb://x",
            JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
            TenantId = "t1",
            Applications = new List<Applications>(applications)
        };

        [Fact]
        public async Task UpdateProjectAsync_DeleteProvisionedApplication_UnbindsItsOwnHost()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://del.example.com",
                CookieDomain = "example.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            ConsumerMessage<DisableDomainBindingRequest>? sent = null;
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                .Callback<ConsumerMessage<DisableDomainBindingRequest>>(m => sent = m)
                .Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Delete,
                ApplicationDomain = "https://del.example.com"
            });

            response.IsSuccess.Should().BeTrue();
            sent.Should().NotBeNull();
            // The application's own host — never the shared blocksapi one, which
            // still serves every other app under example.com.
            sent!.Payload.Domain.Should().Be("https://del.example.com");
            // The tenant id, which is what the consumer looks the project up by.
            sent.Payload.ProjectId.Should().Be("t1");
            // Delete means delete: the certificate goes with the vhost.
            sent.Payload.DeleteCertificate.Should().BeTrue();
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteApplication_LeavesTheSharedApiHostAloneByDefault()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://del.example.com",
                CookieDomain = "example.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var sent = new List<DisableDomainBindingRequest>();
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                .Callback<ConsumerMessage<DisableDomainBindingRequest>>(m => sent.Add(m.Payload))
                .Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Delete,
                ApplicationDomain = "https://del.example.com"
            });

            response.IsSuccess.Should().BeTrue();
            sent.Select(p => p.Domain).Should().BeEquivalentTo("https://del.example.com");
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteApplication_ReleasesTheSharedApiHostWhenAsked()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://del.example.com",
                CookieDomain = "example.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var sent = new List<DisableDomainBindingRequest>();
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                .Callback<ConsumerMessage<DisableDomainBindingRequest>>(m => sent.Add(m.Payload))
                .Returns(Task.CompletedTask);

            var response = await Service(WithCnameRecordDomain("blocksapi")).UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Delete,
                ApplicationDomain = "https://del.example.com",
                DeleteSharedApiHost = true
            });

            response.IsSuccess.Should().BeTrue();
            // The API host is built from the cookie domain captured before the
            // record was removed — the worker can no longer look it up.
            sent.Select(p => p.Domain).Should().BeEquivalentTo("https://del.example.com", "blocksapi.example.com");
            sent.Should().OnlyContain(p => p.DeleteCertificate);
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteApplication_SkipsTheSharedApiHostWithoutACnameLabel()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://del.example.com",
                CookieDomain = "example.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var sent = new List<DisableDomainBindingRequest>();
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                .Callback<ConsumerMessage<DisableDomainBindingRequest>>(m => sent.Add(m.Payload))
                .Returns(Task.CompletedTask);

            // No CnameRecordDomain configured would build ".example.com".
            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Delete,
                ApplicationDomain = "https://del.example.com",
                DeleteSharedApiHost = true
            });

            response.IsSuccess.Should().BeTrue();
            sent.Select(p => p.Domain).Should().BeEquivalentTo("https://del.example.com");
        }

        [Fact]
        public async Task UpdateProjectAsync_RenameApplication_KeepsTheCertificate()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://old.example.com",
                CookieDomain = "example.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            ConsumerMessage<DisableDomainBindingRequest>? sent = null;
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                .Callback<ConsumerMessage<DisableDomainBindingRequest>>(m => sent = m)
                .Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = "https://old.example.com",
                Application = new Application { Domain = "https://new.example.com", CookieDomain = "example.com" }
            });

            response.IsSuccess.Should().BeTrue();
            // A rename is a move, not a removal — the lineage survives.
            sent.Should().NotBeNull();
            sent!.Payload.DeleteCertificate.Should().BeFalse();
        }

        [Fact]
        public async Task UpdateProjectAsync_DeletePlatformHostedApplication_IgnoresTheCertificateChoice()
        {
            using var _ = new BlocksTestContext();
            // Served by shared platform infrastructure, so its certificate is not
            // this project's to remove no matter what the caller asks for.
            var tenant = TenantWith(new Applications
            {
                Domain = "https://xyz.slsblx.com",
                CookieDomain = "slsblx.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Delete,
                ApplicationDomain = "https://xyz.slsblx.com",
                DeleteSharedApiHost = true
            });

            response.IsSuccess.Should().BeTrue();
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()), Times.Never);
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteUnprovisionedApplication_DoesNotUnbind()
        {
            using var _ = new BlocksTestContext();
            // Never verified, so nothing was ever written to the proxy for it.
            var tenant = TenantWith(new Applications { Domain = "https://del.example.com", IsDomainVerified = false });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Delete,
                ApplicationDomain = "https://del.example.com"
            });

            response.IsSuccess.Should().BeTrue();
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()), Times.Never);
        }

        [Fact]
        public async Task UpdateProjectAsync_EditMovesHost_UnbindsPreviousHost()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://old.example.com",
                CookieDomain = "example.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            ConsumerMessage<DisableDomainBindingRequest>? sent = null;
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                .Callback<ConsumerMessage<DisableDomainBindingRequest>>(m => sent = m)
                .Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = "https://old.example.com",
                Application = new Application { Domain = "https://new.example.com", CookieDomain = "example.com" }
            });

            response.IsSuccess.Should().BeTrue();
            // The record has already been rewritten in place; the unbind still has
            // to name the host the application answered on before the edit.
            sent.Should().NotBeNull();
            sent!.Payload.Domain.Should().Be("https://old.example.com");
        }

        [Fact]
        public async Task UpdateProjectAsync_EditKeepsHost_DoesNotUnbind()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://app.example.com",
                CookieDomain = "example.com",
                IsDomainVerified = true
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = "https://app.example.com",
                // Only the cookie domain moves — the vhost stays in use.
                Application = new Application { Domain = "https://app.example.com", CookieDomain = "sub.example.com" }
            });

            response.IsSuccess.Should().BeTrue();
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()), Times.Never);
        }

        [Fact]
        public async Task DisableProjectAsync_NotFound_ReturnsError()
        {
            using var _ = new BlocksTestContext();
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Returns((Tenant?)null);

            var response = await Service().DisableProjectAsync("missing");

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("project_not_found");
        }

        [Fact]
        public async Task DisableProjectAsync_Found_DisablesAndUnbindsEveryProvisionedHost()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(
                new Applications { Domain = "https://app.example.com", CookieDomain = "example.com", IsDomainVerified = true },
                new Applications { Domain = "https://admin.example.com", CookieDomain = "example.com", IsDomainVerified = true },
                // Platform-hosted and never provisioned by this project — both stay put.
                new Applications { Domain = "https://xyz.slsblx.com", CookieDomain = "slsblx.com", IsDomainVerified = true },
                new Applications { Domain = "https://unverified.example.com", CookieDomain = "example.com" });
            _tenants.Setup(t => t.GetTenantByID("t1")).Returns(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var sent = new List<DisableDomainBindingRequest>();
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                .Callback<ConsumerMessage<DisableDomainBindingRequest>>(m => sent.Add(m.Payload))
                .Returns(Task.CompletedTask);

            var response = await Service().DisableProjectAsync("t1");

            response.IsSuccess.Should().BeTrue();
            tenant.IsDisabled.Should().BeTrue();
            _repo.Verify(r => r.DeletePrjectPeopleAsync("t1"), Times.Once);
            // Each application's own host, not just the first one, and never the
            // shared blocksapi host that other projects under example.com rely on.
            sent.Select(p => p.Domain).Should().BeEquivalentTo("https://app.example.com", "https://admin.example.com");
            // Disabling is reversible, so the certificates are left for a restore.
            sent.Should().OnlyContain(p => !p.DeleteCertificate);
        }

        [Fact]
        public async Task GetAssetAsync_DelegatesToRepository()
        {
            var asset = new TenantAsset { TenantGroupId = "g" };
            _repo.Setup(r => r.GetTenantAssetAsync(It.IsAny<GetAssetRequest>())).ReturnsAsync((asset, 3L));

            var response = await Service().GetAssetAsync(new GetAssetRequest { TenantGroupId = "g" });

            response.IsSuccess.Should().BeTrue();
            response.Assets.Should().BeSameAs(asset);
            response.TotalCount.Should().Be(3);
        }

        [Fact]
        public async Task AddAssetAsync_NewResource_SavesAndUpdatesRepo()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset { TenantGroupId = "g", Resources = new List<Resource>() };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "repo" }
            });

            response.IsSuccess.Should().BeTrue();
            response.Status.Should().Be(AssetMutationStatus.Added);
            asset.Resources.Should().ContainSingle(r => r.ResourceId == "r1");
            _repo.Verify(r => r.SaveTenantAssetAsync(asset), Times.Once);
            _repo.Verify(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>()), Times.Once);
        }

        [Fact]
        public async Task AddAssetAsync_NewResource_StampsServerOwnedFields()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset { TenantGroupId = "g", Resources = new List<Resource>() };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);

            await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                // A caller must not be able to import a repository that is already archived.
                Resource = new Resource { ResourceId = "r1", Name = "repo", IsArchived = true }
            });

            var stored = asset.Resources.Single();
            stored.IsArchived.Should().BeFalse();
            stored.CreatedDate.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
            stored.LastUpdatedDate.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        }

        // Deleting archives the row, so re-adding the same repository has to revive it rather
        // than leave a second entry behind for the same id.
        [Fact]
        public async Task AddAssetAsync_ArchivedResource_RestoresWithoutDuplicating()
        {
            using var _ = new BlocksTestContext();
            var created = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource>
                {
                    new()
                    {
                        ResourceId = "r1",
                        Name = "owner/repo",
                        Link = "https://github.com/owner/repo",
                        CreatedDate = created,
                        IsArchived = true
                    }
                }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "owner/repo", Link = "https://github.com/owner/repo" }
            });

            response.Status.Should().Be(AssetMutationStatus.Restored);
            asset.Resources.Should().HaveCount(1);
            asset.Resources[0].IsArchived.Should().BeFalse();
            asset.Resources[0].CreatedDate.Should().Be(created);
            _repo.Verify(r => r.SaveTenantAssetAsync(asset), Times.Once);
            // The sync revives the rows that survived the delete and inserts only where one is missing.
            _repo.Verify(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>()), Times.Once);
        }

        [Fact]
        public async Task AddAssetAsync_ArchivedResourceRenamedWhileGone_RestoresWithTheNewDetails()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource>
                {
                    new() { ResourceId = "r1", Name = "owner/old", Link = "https://github.com/owner/old", IsArchived = true }
                }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "owner/new", Link = "https://github.com/owner/new" }
            });

            response.Status.Should().Be(AssetMutationStatus.Restored);
            asset.Resources[0].Name.Should().Be("owner/new");
            asset.Resources[0].Link.Should().Be("https://github.com/owner/new");
            asset.Resources[0].IsArchived.Should().BeFalse();
        }

        [Fact]
        public async Task DeleteAssetAsync_ArchivesTheResourceInsteadOfRemovingIt()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource>
                {
                    new() { ResourceId = "r1", Name = "repo" },
                    new() { ResourceId = "r2", Name = "other" }
                }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);

            var response = await Service().DeleteAssetAsync(new DeleteAssetRequest
            {
                TenantGroupId = "g",
                ResourceId = "r1"
            });

            response.IsSuccess.Should().BeTrue();
            asset.Resources.Should().HaveCount(2);
            asset.Resources.Single(r => r.ResourceId == "r1").IsArchived.Should().BeTrue();
            asset.Resources.Single(r => r.ResourceId == "r2").IsArchived.Should().BeFalse();
            _repo.Verify(r => r.SaveTenantAssetAsync(asset), Times.Once);
            // The copy every tenant in the group holds is flagged too.
            _repo.Verify(r => r.ArchiveRepoResourceAsync(It.Is<DeleteAssetRequest>(
                d => d.TenantGroupId == "g" && d.ResourceId == "r1")), Times.Once);
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("r1")]
        public async Task DeleteAssetAsync_UnknownOrAlreadyArchivedResource_ReturnsError(string resourceId)
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource> { new() { ResourceId = "r1", IsArchived = true } }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);

            var response = await Service().DeleteAssetAsync(new DeleteAssetRequest
            {
                TenantGroupId = "g",
                ResourceId = resourceId
            });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("resource_not_found");
            _repo.Verify(r => r.SaveTenantAssetAsync(It.IsAny<TenantAsset>()), Times.Never);
            _repo.Verify(r => r.ArchiveRepoResourceAsync(It.IsAny<DeleteAssetRequest>()), Times.Never);
        }

        [Fact]
        public async Task DeleteAssetAsync_NoAssetForGroup_ReturnsError()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync((TenantAsset?)null);

            var response = await Service().DeleteAssetAsync(new DeleteAssetRequest
            {
                TenantGroupId = "g",
                ResourceId = "r1"
            });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("resource_not_found");
        }

        private List<ConsumerMessage<ProjectDeleteQueue>> CaptureTeardownMessages()
        {
            var sent = new List<ConsumerMessage<ProjectDeleteQueue>>();
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<ProjectDeleteQueue>>()))
                .Callback<ConsumerMessage<ProjectDeleteQueue>>(sent.Add)
                .Returns(Task.CompletedTask);
            return sent;
        }

        /// <summary>
        /// Group + resource and nothing else. A ProjectId here would narrow blocks-release to one
        /// project, leaving the same repository deployed in every other project of the group.
        /// </summary>
        [Fact]
        public async Task DeleteAssetAsync_AsksReleaseToTearTheResourceDownAcrossTheGroup()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource> { new() { ResourceId = "r1", Name = "repo" } }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);
            var sent = CaptureTeardownMessages();

            var response = await Service().DeleteAssetAsync(new DeleteAssetRequest
            {
                TenantGroupId = "g",
                ResourceId = "r1"
            });

            response.IsSuccess.Should().BeTrue();
            sent.Should().ContainSingle();
            sent[0].ConsumerName.Should().Be("blocks_release_project_delete_listener");
            sent[0].Payload.TenantGroupId.Should().Be("g");
            sent[0].Payload.ResourceId.Should().Be("r1");
            sent[0].Payload.ProjectId.Should().BeNull();
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("r1")]
        public async Task DeleteAssetAsync_NothingWasDeleted_AsksReleaseForNothing(string resourceId)
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource> { new() { ResourceId = "r1", IsArchived = true } }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);
            var sent = CaptureTeardownMessages();

            await Service().DeleteAssetAsync(new DeleteAssetRequest { TenantGroupId = "g", ResourceId = resourceId });

            sent.Should().BeEmpty();
        }

        /// <summary>
        /// The rows are already written by the time the message goes out, so a broker that is down must
        /// not report a completed delete back to the user as a failure.
        /// </summary>
        [Fact]
        public async Task DeleteAssetAsync_ReleaseUnreachable_StillReportsTheDeleteAsDone()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource> { new() { ResourceId = "r1", Name = "repo" } }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);
            _messageClient
                .Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<ProjectDeleteQueue>>()))
                .ThrowsAsync(new System.InvalidOperationException("broker down"));

            var response = await Service().DeleteAssetAsync(new DeleteAssetRequest
            {
                TenantGroupId = "g",
                ResourceId = "r1"
            });

            response.IsSuccess.Should().BeTrue();
            asset.Resources[0].IsArchived.Should().BeTrue();
            _repo.Verify(r => r.ArchiveRepoResourceAsync(It.IsAny<DeleteAssetRequest>()), Times.Once);
        }

        /// <summary>
        /// Group + project and no ResourceId: every repository of this project goes, and naming one
        /// would instead single that repository out across every project in the group.
        /// </summary>
        // The tenant comes from the Genesis cache (plain string). The broadcast must carry the stored (encrypted)
        // form, and the cached object itself must stay plain.
        [Fact]
        public async Task DisableProjectAsync_WithKey_BroadcastsEncryptedConnection_AndLeavesCachedTenantPlain()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith();
            var plainConnection = tenant.DbConnectionString;
            _tenants.Setup(t => t.GetTenantByID("t1")).Returns(tenant);
            TenantCacheUpdateMessage? broadcast = null;
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>()))
                .Callback<TenantCacheUpdateMessage>(m => broadcast = m).Returns(Task.CompletedTask);

            await Service(connectionProtector: Blocks.TestSupport.TestTenantDbKeys.Protector()).DisableProjectAsync("t1");

            broadcast!.Tenant!.DbConnectionString.Should().StartWith("enc:v1:");
            broadcast.Tenant.IsDisabled.Should().BeTrue();
            tenant.DbConnectionString.Should().Be(plainConnection);
        }

        [Fact]
        public async Task DisableProjectAsync_AsksReleaseToTearDownEveryRepoOfThatProject()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith();
            tenant.TenantGroupId = "g";
            _tenants.Setup(t => t.GetTenantByID("t1")).Returns(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);
            var sent = CaptureTeardownMessages();

            var response = await Service().DisableProjectAsync("t1");

            response.IsSuccess.Should().BeTrue();
            sent.Should().ContainSingle();
            sent[0].ConsumerName.Should().Be("blocks_release_project_delete_listener");
            sent[0].Payload.TenantGroupId.Should().Be("g");
            sent[0].Payload.ProjectId.Should().Be("t1");
            sent[0].Payload.ResourceId.Should().BeNull();
        }

        /// <summary>
        /// A message with no group is dropped by the consumer, so it is not worth the round trip.
        /// </summary>
        [Fact]
        public async Task DisableProjectAsync_ProjectWithoutAGroup_AsksReleaseForNothing()
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith();
            _tenants.Setup(t => t.GetTenantByID("t1")).Returns(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);
            var sent = CaptureTeardownMessages();

            await Service().DisableProjectAsync("t1");

            sent.Should().BeEmpty();
        }

        [Fact]
        public async Task AddAssetAsync_RenamedResource_UpdatesInPlaceWithoutDuplicating()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource>
                {
                    new() { ResourceId = "r1", Name = "owner/old-name", Link = "https://github.com/owner/old-name" }
                }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "owner/new-name", Link = "https://github.com/owner/new-name" }
            });

            response.IsSuccess.Should().BeTrue();
            response.Status.Should().Be(AssetMutationStatus.Updated);
            asset.Resources.Should().HaveCount(1);
            asset.Resources[0].Name.Should().Be("owner/new-name");
            asset.Resources[0].Link.Should().Be("https://github.com/owner/new-name");
            _repo.Verify(r => r.SaveTenantAssetAsync(asset), Times.Once);
            _repo.Verify(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>()), Times.Once);
        }

        [Fact]
        public async Task AddAssetAsync_UnchangedResource_DoesNotSaveTheGroupAsset()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource> { new() { ResourceId = "r1", Name = "repo", Link = "link" } }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);
            _repo.Setup(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>())).ReturnsAsync(0L);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "repo", Link = "link" }
            });

            response.IsSuccess.Should().BeTrue();
            response.Status.Should().Be(AssetMutationStatus.Unchanged);
            asset.Resources.Should().HaveCount(1);
            _repo.Verify(r => r.SaveTenantAssetAsync(It.IsAny<TenantAsset>()), Times.Never);
        }

        // Prod, group 6ca5156e…: the repository had been deleted, stg and prod were created while
        // it was gone (a new environment inherits only live repositories), and adding it back
        // revived dev's row alone. Every environment is synced even when the group's entry is
        // already right, so adding the repository again fills in the environments that lack it.
        [Fact]
        public async Task AddAssetAsync_UnchangedResourceMissingFromAnEnvironment_SyncsAndReportsUpdated()
        {
            using var _ = new BlocksTestContext();
            var asset = new TenantAsset
            {
                TenantGroupId = "g",
                Resources = new List<Resource> { new() { ResourceId = "r1", Name = "repo", Link = "link" } }
            };
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync(asset);
            _repo.Setup(r => r.SyncRepoResourceAsync(It.Is<AddAssetRequest>(a => a.TenantGroupId == "g" && a.Resource.ResourceId == "r1")))
                 .ReturnsAsync(2L);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "repo", Link = "link" }
            });

            response.IsSuccess.Should().BeTrue();
            response.Status.Should().Be(AssetMutationStatus.Updated);
            _repo.Verify(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>()), Times.Once);
            _repo.Verify(r => r.SaveTenantAssetAsync(It.IsAny<TenantAsset>()), Times.Never);
        }

        // An environment that could not be written must not be reported as done: the caller sees
        // the failure and adding the repository again retries it.
        [Fact]
        public async Task AddAssetAsync_EnvironmentWriteFails_Throws()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g"))
                 .ReturnsAsync(new TenantAsset { TenantGroupId = "g", Resources = new List<Resource>() });
            _repo.Setup(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>()))
                 .ThrowsAsync(new AggregateException(new InvalidOperationException("stg")));

            var act = () => Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "repo", Link = "link" }
            });

            await act.Should().ThrowAsync<AggregateException>();
        }

        // The paged read truncates Resources to a single page, so saving its result back would
        // delete every resource past that page.
        [Fact]
        public async Task AddAssetAsync_ReadsTheAssetUnpaged()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g"))
                 .ReturnsAsync(new TenantAsset { TenantGroupId = "g", Resources = new List<Resource>() });

            await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1" }
            });

            _repo.Verify(r => r.GetTenantAssetAsync(It.IsAny<GetAssetRequest>()), Times.Never);
        }

        [Fact]
        public async Task AddAssetAsync_NoExistingAsset_CreatesGroupAsset()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("g")).ReturnsAsync((TenantAsset?)null);

            TenantAsset? saved = null;
            _repo.Setup(r => r.SaveTenantAssetAsync(It.IsAny<TenantAsset>()))
                 .Callback<TenantAsset>(a => saved = a)
                 .Returns(Task.CompletedTask);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "g",
                Resource = new Resource { ResourceId = "r1", Name = "repo" }
            });

            response.Status.Should().Be(AssetMutationStatus.Added);
            saved.Should().NotBeNull();
            saved!.TenantGroupId.Should().Be("g");
            saved.Resources.Should().ContainSingle(r => r.ResourceId == "r1");
        }

        [Fact]
        public async Task UpdateTokenValidationParametersAsync_NotFound_ReturnsError()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync((Tenant?)null);

            var response = await Service().UpdateTokenValidationParametersAsync(new UpdateTokenValidationParametersRequest());

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("project_not_found");
        }

        [Fact]
        public async Task UpdateTokenValidationParametersAsync_Found_UpdatesAndClearsCache()
        {
            using var _ = new BlocksTestContext(tenantId: "t1");
            var tenant = new Tenant { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" }, TenantId = "t1" };
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);
            _cache.Setup(c => c.RemoveKeyAsync(It.IsAny<string>())).ReturnsAsync(true);

            var response = await Service().UpdateTokenValidationParametersAsync(new UpdateTokenValidationParametersRequest
            {
                ProviderName = "auth0",
                Issuer = "https://issuer",
                JwksUrl = "https://jwks"
            });

            response.IsSuccess.Should().BeTrue();
            tenant.ThirdPartyJwtTokenParameters.ProviderName.Should().Be("auth0");
            _cache.Verify(c => c.RemoveKeyAsync(It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task GetProjectTokenValidationParametersAsync_NotFound_ReturnsNotFound()
        {
            _repo.Setup(r => r.GetByTenantIdAsync("missing")).ReturnsAsync((Tenant?)null);

            var result = await Service().GetProjectTokenValidationParametersAsync("missing");

            result.Should().BeOfType<NotFoundObjectResult>();
        }

        [Fact]
        public async Task GetProjectTokenValidationParametersAsync_Configured_ReturnsOk()
        {
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                ThirdPartyJwtTokenParameters = new ThirdPartyJwtTokenParameters { JwksUrl = "https://jwks" }
            };
            _repo.Setup(r => r.GetByTenantIdAsync("t1")).ReturnsAsync(tenant);

            var result = await Service().GetProjectTokenValidationParametersAsync("t1");

            result.Should().BeOfType<OkObjectResult>();
        }

        [Fact]
        public async Task GetProjectTokenValidationParametersAsync_NotConfigured_ReturnsOkWithFalse()
        {
            var tenant = new Tenant
            { DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                TenantId = "t1",
                ThirdPartyJwtTokenParameters = new ThirdPartyJwtTokenParameters()
            };
            _repo.Setup(r => r.GetByTenantIdAsync("t1")).ReturnsAsync(tenant);

            var result = await Service().GetProjectTokenValidationParametersAsync("t1");

            var ok = result.Should().BeOfType<OkObjectResult>().Subject;
            ok.Value.Should().NotBeNull();
        }

        [Fact]
        public async Task SaveThirdPartyJWTClaimsAsync_New_SavesAndReturnsItemId()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.SaveJWTClaimsAsync(It.IsAny<ThirdPartyJWTClaims>()))
                 .ReturnsAsync(new BaseResponse { IsSuccess = true });

            var response = await Service().SaveThirdPartyJWTClaimsAsync(new SaveThirdPartyJWTClaimsRequest
            {
                UserId = "u1",
                Email = "e@x.com",
                Name = "N"
            });

            response.IsSuccess.Should().BeTrue();
            response.ItemId.Should().NotBeNullOrEmpty();
            _repo.Verify(r => r.SaveJWTClaimsAsync(It.IsAny<ThirdPartyJWTClaims>()), Times.Once);
        }

        [Fact]
        public async Task SaveThirdPartyJWTClaimsAsync_Existing_LoadsThenSaves()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.SaveJWTClaimsAsync(It.IsAny<ThirdPartyJWTClaims>()))
                 .ReturnsAsync(new BaseResponse { IsSuccess = true });
            _repo.Setup(r => r.GetThirdPartyJWTClaimsAsync("c-1"))
                 .ReturnsAsync(new ThirdPartyJWTClaims { ItemId = "c-1" });

            var response = await Service().SaveThirdPartyJWTClaimsAsync(new SaveThirdPartyJWTClaimsRequest
            {
                ItemId = "c-1",
                UserId = "u1"
            });

            response.IsSuccess.Should().BeTrue();
            response.ItemId.Should().Be("c-1");
        }

        [Fact]
        public async Task GetThirdPartyJWTClaimsAsync_DelegatesToRepository()
        {
            var claims = new ThirdPartyJWTClaims { ItemId = "c-1" };
            _repo.Setup(r => r.GetThirdPartyJWTClaimsForViewAsync()).ReturnsAsync(claims);

            var result = await Service().GetThirdPartyJWTClaimsAsync();

            result.Should().BeSameAs(claims);
        }

        [Fact]
        public async Task UpdateTenantGroupAsync_UpdatesAndReturnsSuccess()
        {
            var response = await Service().UpdateTenantGroupAsync(new UpdateTenantGroupRequest
            {
                TenantGroupId = "g",
                Name = "New Name"
            });

            response.IsSuccess.Should().BeTrue();
            _repo.Verify(r => r.UpdateTenantGroupAsync(It.IsAny<UpdateTenantGroupRequest>()), Times.Once);
        }

        [Fact]
        public async Task ConfigureProjectAsync_FileSystemStorage_UploadsCertificatesAndUpdatesProject()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();

            var project = NewTenantForConfigure();

            await Service().ConfigureProjectAsync(project);

            _repo.Verify(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()), Times.Once);
            _certManager.Verify(c => c.UploadPrivateCertificateAsync(
                CertificateStorageType.Filefilesystem, It.IsAny<X509Certificate2>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            _repo.Verify(r => r.SetPublicCertificatePathAsync("item-1", "https://download/cert"), Times.Once);
            _repo.Verify(r => r.UpdateProjectAsync(It.IsAny<Tenant>()), Times.Never);
            _repo.Verify(r => r.CreateDefaultConfigurationAsync(It.IsAny<ProjectStatusTracer>(), project), Times.Once);
            // Public certificate download URL should be persisted on the project.
            project.JwtTokenParameters.PublicCertificatePath.Should().Be("https://download/cert");
        }

        [Fact]
        public async Task ConfigureProjectAsync_DoesNotWriteASecondCreatorRow_WhenTheEnvironmentAlreadyHasAnOwner()
        {
            // The API now records ownership of a brand-new group before queueing it, so the
            // worker arrives at an environment that already has a creator row. The tracer flag
            // does not cover this -- it is a fresh tracer -- and neither does it cover a resumed
            // run that wrote the row and crashed before the flag was saved. Two creator rows for
            // one person on one tenant is what both used to produce.
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            _repo.Setup(r => r.GetOwnerUserIdAsync("t1")).ReturnsAsync("creator-1");

            await Service().ConfigureProjectAsync(NewTenantForConfigure());

            _repo.Verify(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()), Times.Never);
        }

        private ProjectManagementService ServiceWithBilling(IProjectBilling billing) => new(
            _repo.Object, _blocksSecret.Object, _messageClient.Object, _configuration,
            _storage.Object, _tenants.Object, _certManager.Object, _encoding.Object, _cache.Object,
            new CryptoService(),
            HttpFactoryStub.Unreachable(),
            Blocks.TestSupport.TestTenantDbKeys.NoKey(),
            _domainUsage.Object,
            projectBilling: billing);

        [Fact]
        public async Task ConfigureProjectAsync_TellsBillingTheProjectWithEveryEnvironmentAndItsOwner()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            var project = NewTenantForConfigure();
            project.TenantGroupId = "group-1";
            project.Name = "Proj";
            project.Environment = "dev";
            var prod = NewTenantForConfigure();
            prod.TenantId = "t0";
            prod.TenantGroupId = "group-1";
            prod.Environment = "prod";
            prod.Name = "Proj";
            _repo.Setup(r => r.GetByGroupIdAsync("group-1")).ReturnsAsync(new List<Tenant> { prod });
            _repo.Setup(r => r.GetGroupOwnerAsync("group-1"))
                 .ReturnsAsync(new ProjectPeople { UserId = "owner-1", Email = "owner@example.com" });
            var billing = new Mock<IProjectBilling>();
            ProjectBillingInfo? told = null;
            billing.Setup(b => b.ProjectConfiguredAsync(It.IsAny<ProjectBillingInfo>(), It.IsAny<System.Threading.CancellationToken>()))
                   .Callback<ProjectBillingInfo, System.Threading.CancellationToken>((info, _) => told = info)
                   .Returns(Task.CompletedTask);

            await ServiceWithBilling(billing.Object).ConfigureProjectAsync(project);

            told.Should().NotBeNull();
            told!.TenantGroupId.Should().Be("group-1");
            told.Name.Should().Be("Proj");
            told.OwnerUserId.Should().Be("owner-1");
            told.OwnerEmail.Should().Be("owner@example.com");
            told.Environments.Select(e => (e.TenantId, e.IsProduction)).Should().BeEquivalentTo(new[] { ("t0", true), ("t1", false) });
        }

        [Fact]
        public async Task ConfigureProjectAsync_TellsBillingTheOwnersEmailFromTheUserRecordWhenTheCreatorRowHasNone()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            var project = NewTenantForConfigure();
            project.TenantGroupId = "group-1";
            _repo.Setup(r => r.GetGroupOwnerAsync("group-1")).ReturnsAsync(new ProjectPeople { UserId = "owner-1", Email = "" });
            _repo.Setup(r => r.GetUserEmailAsync("owner-1")).ReturnsAsync("owner@example.com");
            var billing = new Mock<IProjectBilling>();
            ProjectBillingInfo? told = null;
            billing.Setup(b => b.ProjectConfiguredAsync(It.IsAny<ProjectBillingInfo>(), It.IsAny<System.Threading.CancellationToken>()))
                   .Callback<ProjectBillingInfo, System.Threading.CancellationToken>((info, _) => told = info)
                   .Returns(Task.CompletedTask);

            await ServiceWithBilling(billing.Object).ConfigureProjectAsync(project);

            told!.OwnerUserId.Should().Be("owner-1");
            told.OwnerEmail.Should().Be("owner@example.com");
        }

        [Theory]
        [InlineData("starter", "starter")]
        [InlineData(null, null)]
        [InlineData("Not A Code", null)]
        public async Task ConfigureProjectAsync_TellsBillingThePlanChosenAtCreation(string? stored, string? told)
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            var project = NewTenantForConfigure();
            project.TenantGroupId = "group-1";
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("group-1"))
                 .ReturnsAsync(new TenantAsset { TenantGroupId = "group-1", Resources = [], BillingPlanCode = stored });
            var billing = new Mock<IProjectBilling>();
            ProjectBillingInfo? info = null;
            billing.Setup(b => b.ProjectConfiguredAsync(It.IsAny<ProjectBillingInfo>(), It.IsAny<System.Threading.CancellationToken>()))
                   .Callback<ProjectBillingInfo, System.Threading.CancellationToken>((i, _) => info = i)
                   .Returns(Task.CompletedTask);

            await ServiceWithBilling(billing.Object).ConfigureProjectAsync(project);

            info.Should().NotBeNull();
            info!.PlanCode.Should().Be(told);
        }

        [Fact]
        public async Task ConfigureProjectAsync_BillingFailure_DoesNotFailTheSetup()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            var project = NewTenantForConfigure();
            project.TenantGroupId = "group-1";
            var billing = new Mock<IProjectBilling>();
            billing.Setup(b => b.ProjectConfiguredAsync(It.IsAny<ProjectBillingInfo>(), It.IsAny<System.Threading.CancellationToken>()))
                   .ThrowsAsync(new System.InvalidOperationException("billing down"));

            await ServiceWithBilling(billing.Object).ConfigureProjectAsync(project);

            _repo.Verify(r => r.SaveStatusTracerAsync(It.Is<ProjectStatusTracer>(t => t.ErrorMessage != null)), Times.Never);
            billing.Verify(b => b.ProjectConfiguredAsync(It.IsAny<ProjectBillingInfo>(), It.IsAny<System.Threading.CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ConfigureProjectAsync_AnnouncesTenantUpdate_SoCachedCopiesAreReplaced()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            _repo.Setup(r => r.GetByIdAsync("item-1")).ReturnsAsync(StoredTenantForConfigure());

            var project = NewTenantForConfigure();

            await Service().ConfigureProjectAsync(project);

            // Provisioning is the only write that sets PublicCertificatePath. Without this
            // broadcast, any service that cached the tenant while the certificate was being
            // generated keeps a copy that cannot validate the tenant's tokens.
            _tenants.Verify(t => t.UpdateTenantVersionAsync(It.Is<TenantCacheUpdateMessage>(m =>
                m.Action == "upsert" &&
                m.TenantId == "t1" &&
                m.Tenant!.JwtTokenParameters!.PublicCertificatePath == "https://download/cert")), Times.Once);
        }

        [Fact]
        public async Task ConfigureProjectAsync_AnnouncesTheStoredTenant_NotTheCopyItWasHanded()
        {
            // A repository added while provisioning ran registered its host on the stored row and
            // broadcast it. Announcing the creation-time copy afterwards put every cache back to
            // the host list from before, and the setup guide lost the repository's host.
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            var stored = StoredTenantForConfigure();
            stored.Applications.Add(new Applications { Domain = "https://sbpqto-ehxqx.dev.slsblx.com" });
            _repo.Setup(r => r.GetByIdAsync("item-1")).ReturnsAsync(stored);

            await Service().ConfigureProjectAsync(NewTenantForConfigure());

            _tenants.Verify(t => t.UpdateTenantVersionAsync(It.Is<TenantCacheUpdateMessage>(m => m.Tenant == stored)), Times.Once);
        }

        [Fact]
        public async Task ConfigureProjectAsync_DropsTheCachedPublicCertificate_AfterAnnouncingTheTenant()
        {
            // Prod 2026-12-02: a staging environment deleted and created again kept its TenantId,
            // so validators went on reading the deleted environment's certificate from
            // tetocertpublic::<TenantId> and failed every token signed with the new key ("ASN1
            // corrupted data", 500 on /api/auth/me right after login). The key must go, and only
            // after the broadcast: a reader still holding the old tenant would re-cache the old file.
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            _repo.Setup(r => r.GetByIdAsync("item-1")).ReturnsAsync(StoredTenantForConfigure());
            var calls = new List<string>();
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>()))
                    .Callback(() => calls.Add("announce"))
                    .Returns(Task.CompletedTask);
            _cache.Setup(c => c.RemoveKeyAsync(It.IsAny<string>()))
                  .Callback<string>(key => calls.Add($"remove {key}"))
                  .ReturnsAsync(true);

            await Service().ConfigureProjectAsync(NewTenantForConfigure());

            calls.Should().Equal("announce", "remove tetocertpublic::t1");
        }

        [Fact]
        public async Task ConfigureProjectAsync_DoesNotAnnounce_WhenResumedRunHasNoCertificatePath()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();
            _repo.Setup(r => r.GetByIdAsync("item-1")).ReturnsAsync(NewTenantForConfigure());

            var project = NewTenantForConfigure();

            // A resumed run: the certificates are already marked uploaded, so the upload step
            // short-circuits and never re-assigns the path, and the earlier run never saved it.
            // Broadcasting that tenant would replace good cached copies with a useless one.
            var tracer = new ProjectStatusTracer
            {
                ProjectId = project.ItemId,
                IsCertificatesUploaded = true
            };

            await Service().ConfigureProjectAsync(project, tracer);

            project.JwtTokenParameters.PublicCertificatePath.Should().BeNullOrEmpty();
            _tenants.Verify(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>()), Times.Never);
        }

        [Fact]
        public async Task ConfigureProjectAsync_WhenCertificateGenerationThrows_RecordsError()
        {
            using var _ = new BlocksTestContext();
            _certManager.Setup(c => c.GenerateCertificates(It.IsAny<JwtTokenParameters>()))
                        .Throws(new System.InvalidOperationException("boom"));

            var project = NewTenantForConfigure();

            await Service().ConfigureProjectAsync(project);

            _repo.Verify(r => r.SaveStatusTracerAsync(It.Is<ProjectStatusTracer>(t => t.ErrorMessage == "boom")), Times.Once);
        }

        [Fact]
        public async Task RestoreUnfinishedProjectAsync_ConfiguresEachUnfinishedProjectAndMarksSuccess()
        {
            using var _ = new BlocksTestContext();
            SetupCertificatePipeline();

            var tracer = new ProjectStatusTracer { ProjectId = "p1" };
            _repo.Setup(r => r.GetAllUnfinishedProjectAsync()).ReturnsAsync(new List<ProjectStatusTracer> { tracer });
            _repo.Setup(r => r.GetByIdAsync("p1")).ReturnsAsync(NewTenantForConfigure());

            await Service().RestoreUnfinishedProjectAsync();

            // Configured without error, so it is marked successful and saved.
            _repo.Verify(r => r.SaveStatusTracerAsync(It.Is<ProjectStatusTracer>(t => t.IsProjectCreationSuccess)), Times.Once);
        }

        private static Tenant NewTenantForCloudCertificate() => new()
        {
            DbConnectionString = "mongodb://x",
            TenantId = "t1",
            ItemId = "item-1",
            CreatedBy = "creator",
            Applications = new List<Applications>(),
            JwtTokenParameters = new JwtTokenParameters
            {
                IssueDate = System.DateTime.UtcNow,
                PrivateCertificatePassword = "priv",
                PublicCertificatePassword = "pub",
                CertificateStorageType = CertificateStorageType.Azure,
            },
        };

        [Fact]
        public async Task UploadPublicCertificateAsync_Azure_SkipsCompletion_WhenNotRequired()
        {
            using var server = new TestHttpServer(System.Net.HttpStatusCode.OK);
            _storage.Setup(s => s.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
                    .ReturnsAsync(new GetPreSignedUrlForUploadResponse
                    {
                        UploadUrl = server.Url,
                        UploadCompletionRequired = false,
                    });
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                    .ReturnsAsync(new FileResponse { IsSuccess = true, Url = "https://download/cert" });

            var url = await Service().UploadPublicCertificateAsync(
                CreateSelfSignedCertificate(), NewTenantForCloudCertificate());

            url.Should().Be("https://download/cert");
            _storage.Verify(s => s.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()), Times.Never);
        }

        [Fact]
        public async Task UploadPublicCertificateAsync_Azure_CallsCompletion_AndSucceeds_WhenVerified()
        {
            using var server = new TestHttpServer(System.Net.HttpStatusCode.OK);
            _storage.Setup(s => s.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
                    .ReturnsAsync(new GetPreSignedUrlForUploadResponse
                    {
                        UploadUrl = server.Url,
                        FileVersionId = "v1",
                        UploadCompletionRequired = true,
                    });
            _storage.Setup(s => s.CompleteUploadAsync(It.Is<CompleteUploadRequest>(r => r.FileVersionId == "v1")))
                    .ReturnsAsync(new CompleteUploadResponse
                    {
                        IsSuccess = true,
                        VerificationStatus = Blocks.Genesis.Entities.Data.FileVerificationStatus.Verified,
                    });
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                    .ReturnsAsync(new FileResponse { IsSuccess = true, Url = "https://download/cert" });

            var url = await Service().UploadPublicCertificateAsync(
                CreateSelfSignedCertificate(), NewTenantForCloudCertificate());

            url.Should().Be("https://download/cert");
        }

        [Fact]
        public async Task UploadPublicCertificateAsync_Azure_Throws_WhenCompletionRejects()
        {
            using var server = new TestHttpServer(System.Net.HttpStatusCode.OK);
            _storage.Setup(s => s.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
                    .ReturnsAsync(new GetPreSignedUrlForUploadResponse
                    {
                        UploadUrl = server.Url,
                        FileVersionId = "v1",
                        UploadCompletionRequired = true,
                    });
            _storage.Setup(s => s.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()))
                    .ReturnsAsync(new CompleteUploadResponse
                    {
                        IsSuccess = true,
                        VerificationStatus = Blocks.Genesis.Entities.Data.FileVerificationStatus.Rejected,
                        RejectionReason = "real_file_type_mismatch",
                    });

            var act = async () => await Service().UploadPublicCertificateAsync(
                CreateSelfSignedCertificate(), NewTenantForCloudCertificate());

            await act.Should().ThrowAsync<System.InvalidOperationException>();
        }

        private void SetupCertificatePipeline()
        {
            var cert = CreateSelfSignedCertificate();
            _certManager.Setup(c => c.GenerateCertificates(It.IsAny<JwtTokenParameters>()))
                        .Returns((cert, cert));
            _certManager.Setup(c => c.GeneratePrivateCertificateName(It.IsAny<string>(), It.IsAny<string>()))
                        .Returns("private-cert-name");
            _certManager.Setup(c => c.UploadPrivateCertificateAsync(
                It.IsAny<CertificateStorageType>(), It.IsAny<X509Certificate2>(), It.IsAny<string>(), It.IsAny<string>()))
                        .Returns(Task.CompletedTask);
            _storage.Setup(s => s.UploadFileToLocalStorageAsync(It.IsAny<LocalStorageUploadRequest>()))
                    .ReturnsAsync(new LocalStorageUploadResponse { IsSuccess = true, FileId = "f1" });
            _storage.Setup(s => s.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                    .ReturnsAsync(new FileResponse { IsSuccess = true, Url = "https://download/cert" });
        }

        private static Tenant NewTenantForConfigure() => new()
        {
            DbConnectionString = "mongodb://x",
            TenantId = "t1",
            ItemId = "item-1",
            CreatedBy = "creator",
            Applications = new List<Applications>(),
            JwtTokenParameters = new JwtTokenParameters
            {
                IssueDate = System.DateTime.UtcNow,
                PrivateCertificatePassword = "priv",
                PublicCertificatePassword = "pub",
                CertificateStorageType = CertificateStorageType.Filefilesystem
            }
        };

        // The row as provisioning leaves it in the database: the certificate path saved.
        private static Tenant StoredTenantForConfigure()
        {
            var stored = NewTenantForConfigure();
            stored.JwtTokenParameters.PublicCertificatePath = "https://download/cert";
            return stored;
        }

        // ---- Domain typing -------------------------------------------------------------
        //
        // Tenant.Applications is the origin allow-list every request is checked against, and it
        // mixes three unrelated things: the hosts Blocks generates for this project, the hosts
        // the customer brought, and the two platform apps that appear in every tenant's list.
        // DomainType is what tells them apart.

        private void EncodeSlugsPerInput(params (string Input, string Slug)[] slugs)
        {
            var map = slugs.ToDictionary(s => s.Input, s => s.Slug);

            _encoding.Setup(e => e.EncodeToBase26Async(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
                     .ReturnsAsync((string input, string _, int __) =>
                         map.TryGetValue(input, out var slug) ? slug : "abcde");
        }

        private static Resource RepositoryNamed(string resourceId) =>
            new() { ResourceId = resourceId, Name = resourceId, Link = $"https://git/{resourceId}" };

        [Fact]
        public async Task SaveProjectAsync_GivesEveryRepositoryItsOwnPlatformSubdomain()
        {
            // A project created with several repositories used to register only the first one's
            // generated host, which left every other repository serving from a domain that was
            // not an allowed origin. The same path runs when an environment is added to a group
            // that already owns repositories, so it was the common case, not the edge case.
            using var _ = new BlocksTestContext();
            EncodeSlugsPerInput(("repo-1", "aaaaa"), ("repo-2", "bbbbb"));

            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            await Service().SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                Resources = [RepositoryNamed("repo-1"), RepositoryNamed("repo-2")],
                applicationContexts = [new() { Environment = "dev" }]
            });

            inserted.Should().NotBeNull();

            var generated = inserted!.Applications
                .Where(a => a.DomainType == DomainType.PlatformSubdomain)
                .Select(a => a.Domain);

            generated.Should().BeEquivalentTo(
                new[] { "https://dabcde-aaaaa.blocks.dev", "https://dabcde-bbbbb.blocks.dev" },
                "each repository is reachable at its own host in this environment");
        }

        [Fact]
        public async Task SaveProjectAsync_KeepsTheFirstRepositorysHostAtIndexZero()
        {
            // Applications[0] is read as "the project's own domain" by the IAM account-action
            // urls and by the token audience, so widening the list must not disturb it.
            using var _ = new BlocksTestContext();
            EncodeSlugsPerInput(("repo-1", "aaaaa"), ("repo-2", "bbbbb"));

            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            await Service().SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                Resources = [RepositoryNamed("repo-1"), RepositoryNamed("repo-2")],
                applicationContexts = [new() { Environment = "dev" }]
            });

            inserted!.Applications[0].Domain.Should().Be("https://dabcde-aaaaa.blocks.dev");
            inserted.JwtTokenParameters.Audiences.Should().BeEquivalentTo(new[] { "https://dabcde-aaaaa.blocks.dev" });
        }

        [Fact]
        public async Task SaveProjectAsync_TagsTheSharedPlatformAppsAsPlatformDefault()
        {
            using var _ = new BlocksTestContext();

            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            await Service().SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                Resources = [RepositoryNamed("repo-1")],
                applicationContexts = [new() { Environment = "dev" }]
            });

            inserted!.Applications
                .Where(a => a.DomainType == DomainType.PlatformDefault)
                .Select(a => a.Domain)
                .Should().BeEquivalentTo(new[] { "https://iam.blocks.dev" },
                    "IAM is the same host in every tenant's list; Studio is absent from this configuration");
        }

        // --- #606 JWT issuer on project creation ---

        private static IConfiguration WithIamBaseUrl(string? url)
        {
            var values = new Dictionary<string, string?>
            {
                { "KbtclIdentifier", ".blocks.dev" },
                { "IamDomain", "https://iam.blocks.dev" },
                { "IamCookieDomain", "blocks.dev" },
                { "CertificateStorageType", "Azure" }
            };
            if (url is not null)
            {
                values["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = url;
            }

            return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        }

        [Fact]
        public async Task SaveProjectAsync_StoresIssuerAsIamBaseUrlPlusTenantId()
        {
            using var _ = new BlocksTestContext();
            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            var response = await Service().SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = [new() { Environment = "dev", Domain = "https://dev.example.com" }]
            });

            response.IsSuccess.Should().BeTrue();
            inserted.Should().NotBeNull();
            inserted!.TenantId.Should().StartWith("D");
            inserted.JwtTokenParameters.Issuer.Should().Be(
                "https://dev-iam.blocksdevelopers.com/" + inserted.TenantId);
            // Sibling JWT fields stay on their existing defaults (H7-adjacent).
            inserted.JwtTokenParameters.Subject.Should().Be(IdentifierConstants.Subject);
            inserted.JwtTokenParameters.CertificateStorageType.Should().Be(CertificateStorageType.Azure);
        }

        [Fact]
        public async Task SaveProjectAsync_TrimsTrailingSlashesFromIamBaseUrl()
        {
            using var _ = new BlocksTestContext();
            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            await Service(WithIamBaseUrl("https://iam.seliseblocks.com/")).SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = [new() { Environment = "prod", Domain = "https://example.com" }]
            });

            inserted!.JwtTokenParameters.Issuer.Should().Be(
                "https://iam.seliseblocks.com/" + inserted.TenantId);
            inserted.JwtTokenParameters.Issuer.Should().NotContain("//" + inserted.TenantId);
        }

        [Fact]
        public async Task SaveProjectAsync_EnvVarOverrideWinsOverConfiguration()
        {
            using var _ = new BlocksTestContext();
            const string envKey = "FrontendRuntime__BLOCKS_IAM_BASE_URL";
            var previous = Environment.GetEnvironmentVariable(envKey);
            Environment.SetEnvironmentVariable(envKey, "https://stg-iam.override.test");
            try
            {
                Tenant? inserted = null;
                _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                     .Callback<Tenant>(t => inserted = t)
                     .Returns(Task.CompletedTask);

                await Service(WithIamBaseUrl("https://stg-iam.blocksdevelopers.com")).SaveProjectAsync(
                    new CreateProjectRequest
                    {
                        Name = "Proj",
                        applicationContexts = [new() { Environment = "stg", Domain = "https://stg.example.com" }]
                    });

                inserted!.JwtTokenParameters.Issuer.Should().Be(
                    "https://stg-iam.override.test/" + inserted.TenantId);
            }
            finally
            {
                Environment.SetEnvironmentVariable(envKey, previous);
            }
        }

        [Fact]
        public async Task SaveProjectAsync_PreservesTenantIdCaseInIssuer()
        {
            using var _ = new BlocksTestContext();
            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            await Service().SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = [new() { Environment = "dev", Domain = "https://dev.example.com" }]
            });

            // Leading environment letter uppercase; GUID remainder lowercase (not lowercased as a whole).
            inserted!.TenantId[0].Should().Be('D');
            inserted.TenantId[1..].Should().Be(inserted.TenantId[1..].ToLowerInvariant());
            inserted.JwtTokenParameters.Issuer.Should().EndWith("/" + inserted.TenantId);
        }

        [Fact]
        public async Task SaveProjectAsync_LeavesIamDomainApplicationUnchanged()
        {
            using var _ = new BlocksTestContext();
            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            await Service().SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                Resources = [RepositoryNamed("repo-1")],
                applicationContexts = [new() { Environment = "dev" }]
            });

            inserted!.Applications.Should().Contain(a =>
                a.Domain == "https://iam.blocks.dev" && a.DomainType == DomainType.PlatformDefault);
        }

        [Fact]
        public async Task SaveProjectAsync_MissingIamBaseUrl_FailsWithoutInserting()
        {
            using var _ = new BlocksTestContext();
            const string envKey = "FrontendRuntime__BLOCKS_IAM_BASE_URL";
            var previous = Environment.GetEnvironmentVariable(envKey);
            Environment.SetEnvironmentVariable(envKey, null);
            try
            {
                var response = await Service(WithIamBaseUrl(null)).SaveProjectAsync(new CreateProjectRequest
                {
                    Name = "Proj",
                    applicationContexts = [new() { Environment = "dev", Domain = "https://dev.example.com" }]
                });

                response.IsSuccess.Should().BeFalse();
                response.Errors.Should().ContainKey("iam_configuration");
                response.Errors["iam_configuration"].Should().Contain("not configured");
                _repo.Verify(r => r.InsertProjectAsync(It.IsAny<Tenant>()), Times.Never);
                _repo.Verify(r => r.UpdateTenantAssetAsync(It.IsAny<TenantAsset>()), Times.Never);
                _repo.Verify(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()), Times.Never);
                _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<Tenant>>()), Times.Never);
            }
            finally
            {
                Environment.SetEnvironmentVariable(envKey, previous);
            }
        }

        [Theory]
        [InlineData("dev-iam.blocksdevelopers.com")]
        [InlineData("https://dev-iam.blocksdevelopers.com/?x=1")]
        [InlineData("https://dev-iam.blocksdevelopers.com/#frag")]
        [InlineData("ftp://dev-iam.blocksdevelopers.com")]
        public async Task SaveProjectAsync_InvalidIamBaseUrl_FailsWithoutInserting(string badUrl)
        {
            using var _ = new BlocksTestContext();
            const string envKey = "FrontendRuntime__BLOCKS_IAM_BASE_URL";
            var previous = Environment.GetEnvironmentVariable(envKey);
            Environment.SetEnvironmentVariable(envKey, null);
            try
            {
                var response = await Service(WithIamBaseUrl(badUrl)).SaveProjectAsync(new CreateProjectRequest
                {
                    Name = "Proj",
                    applicationContexts = [new() { Environment = "dev", Domain = "https://dev.example.com" }]
                });

                response.IsSuccess.Should().BeFalse();
                response.Errors.Should().ContainKey("iam_configuration");
                response.Errors["iam_configuration"].Should().Contain("absolute http or https");
                _repo.Verify(r => r.InsertProjectAsync(It.IsAny<Tenant>()), Times.Never);
            }
            finally
            {
                Environment.SetEnvironmentVariable(envKey, previous);
            }
        }

        [Fact]
        public async Task SaveProjectAsync_MultiEnvironment_FailsPreflightBeforeAnyInsert()
        {
            // Blank IAM base URL fails the whole multi-env request during pre-flight (C3).
            using var _ = new BlocksTestContext();
            const string envKey = "FrontendRuntime__BLOCKS_IAM_BASE_URL";
            var previous = Environment.GetEnvironmentVariable(envKey);
            Environment.SetEnvironmentVariable(envKey, "   ");
            try
            {
                var response = await Service(WithIamBaseUrl(null)).SaveProjectAsync(new CreateProjectRequest
                {
                    Name = "Proj",
                    applicationContexts =
                    [
                        new() { Environment = "dev", Domain = "https://dev.example.com" },
                        new() { Environment = "stg", Domain = "https://stg.example.com" }
                    ]
                });

                response.IsSuccess.Should().BeFalse();
                response.Errors.Should().ContainKey("iam_configuration");
                _repo.Verify(r => r.InsertProjectAsync(It.IsAny<Tenant>()), Times.Never);
                _repo.Verify(r => r.InsertPeopleAsync(It.IsAny<ProjectPeople>()), Times.Never);
                _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<Tenant>>()), Times.Never);
            }
            finally
            {
                Environment.SetEnvironmentVariable(envKey, previous);
            }
        }

        [Fact]
        public void BuildJwtIssuer_EmptyTenantId_Throws()
        {
            // C4: refuse a host-only issuer. Method is private; invoke via reflection.
            var service = Service();
            var method = typeof(ProjectManagementService).GetMethod(
                "BuildJwtIssuer",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            method.Should().NotBeNull();
            var act = () => method!.Invoke(service, new object[] { "" });
            act.Should().Throw<System.Reflection.TargetInvocationException>()
               .WithInnerException<InvalidOperationException>()
               .WithMessage("*TenantId is required*");
        }

        [Fact]
        public async Task SaveProjectAsync_AddingEnvironment_UsesCallerBaseUrlAndLeavesOthersUntouched()
        {
            // H5: new env tenant gets this process's base URL + its own TenantId; we never rewrite
            // existing tenants (no repository Update of siblings).
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("existing-group"))
                 .ReturnsAsync(new TenantAsset { Resources = new List<Resource>() });

            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);

            await Service(WithIamBaseUrl("https://stg-iam.blocksdevelopers.com")).SaveProjectAsync(
                new CreateProjectRequest
                {
                    Name = "Proj",
                    TenantGroupId = "existing-group",
                    applicationContexts = [new() { Environment = "stg", Domain = "https://stg.example.com" }]
                });

            inserted!.TenantId.Should().StartWith("S");
            inserted.JwtTokenParameters.Issuer.Should().Be(
                "https://stg-iam.blocksdevelopers.com/" + inserted.TenantId);
            _repo.Verify(r => r.InsertProjectAsync(It.IsAny<Tenant>()), Times.Once);
        }

        [Theory]
        // Anything under a platform domain was generated for the project, however it was typed in.
        [InlineData("https://app.slsblx.com", DomainType.PlatformSubdomain)]
        [InlineData("https://app.seliseblocks.com", DomainType.PlatformSubdomain)]
        // Anything else is the customer's own.
        [InlineData("https://app.example.com", DomainType.Custom)]
        [InlineData("https://example.co.uk", DomainType.Custom)]
        public async Task UpdateProjectAsync_AddApplication_ClassifiesTheDomainItself(string domain, DomainType expected)
        {
            using var _ = new BlocksTestContext();
            var tenant = TenantWith();
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Add,
                Application = new Application { Domain = domain, CookieDomain = "irrelevant" }
            });

            response.IsSuccess.Should().BeTrue();
            tenant.Applications.Single().DomainType.Should().Be(expected);
        }

        [Fact]
        public async Task UpdateProjectAsync_EditApplication_ReclassifiesTheDomain()
        {
            // Moving a domain off a platform host makes it the customer's, and the type has to
            // follow it -- otherwise a host keeps a label describing where it used to point.
            using var _ = new BlocksTestContext();
            var tenant = TenantWith(new Applications
            {
                Domain = "https://app.slsblx.com",
                CookieDomain = "slsblx.com",
                IsDomainVerified = true,
                DomainType = DomainType.PlatformSubdomain
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()))
                          .Returns(Task.CompletedTask);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = "https://app.slsblx.com",
                Application = new Application { Domain = "https://app.example.com", CookieDomain = "example.com" }
            });

            response.IsSuccess.Should().BeTrue();
            tenant.Applications.Single().DomainType.Should().Be(DomainType.Custom);
        }

        [Fact]
        public void UpdateProjectRequest_CarriesNoDomainType()
        {
            // The request DTO has no DomainType at all, which is the point: a caller that could
            // name its own type could pass its domain off as one of the platform's and inherit
            // the trust that goes with it. This pins that shape.
            typeof(Application).GetProperty("DomainType").Should().BeNull();
        }

        // The KbtclIdentifier of dev, stg and prod. Prod must stay "slsblx.com".
        [Theory]
        [InlineData(".dev.slsblx.com", "dev.slsblx.com")]
        [InlineData(".stg.slsblx.com", "stg.slsblx.com")]
        [InlineData(".slsblx.com", "slsblx.com")]
        public async Task SaveProjectAsync_GivesGeneratedHostsTheCookieDomainOfTheEnvironment(string identifier, string cookieDomain)
        {
            using var _ = new BlocksTestContext();
            Tenant? inserted = null;
            _repo.Setup(r => r.InsertProjectAsync(It.IsAny<Tenant>()))
                 .Callback<Tenant>(t => inserted = t)
                 .Returns(Task.CompletedTask);
            var configuration = new ConfigurationBuilder()
                .AddConfiguration(_configuration)
                .AddInMemoryCollection(new Dictionary<string, string?> { { "KbtclIdentifier", identifier } })
                .Build();

            var response = await Service(configuration).SaveProjectAsync(new CreateProjectRequest
            {
                Name = "Proj",
                applicationContexts = [new() { Environment = "dev", Domain = "https://dev.example.com" }]
            });

            response.IsSuccess.Should().BeTrue();
            var generated = inserted!.Applications.Single(a => a.DomainType == DomainType.PlatformSubdomain);
            generated.Domain.Should().EndWith(identifier);
            generated.CookieDomain.Should().Be(cookieDomain);
            IdentifierHelper.IsCookieDomainValidFor(generated.Domain, generated.CookieDomain).Should().BeTrue();
            // IAM keeps its own configured cookie domain.
            inserted.Applications.Single(a => a.DomainType == DomainType.PlatformDefault).CookieDomain.Should().Be("blocks.dev");
        }

        [Fact]
        public async Task AddAssetAsync_RegistersTheGeneratedHostInEveryEnvironment()
        {
            // One repository, one host per environment: the tenant and repo slugs are keyed on
            // the group and resource ids, so only the environment letter differs.
            using var _ = new BlocksTestContext();
            EncodeSlugsPerInput(("repo-1", "aaaaa"), ("group-1", "ggggg"));

            var dev = TenantWith();
            dev.TenantId = "dev-1";
            dev.Environment = "dev";
            var prod = TenantWith();
            prod.TenantId = "prod-1";
            prod.Environment = "prod";

            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("group-1")).ReturnsAsync((TenantAsset?)null);
            _repo.Setup(r => r.SaveTenantAssetAsync(It.IsAny<TenantAsset>())).Returns(Task.CompletedTask);
            _repo.Setup(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>())).ReturnsAsync(2L);
            _repo.Setup(r => r.GetByGroupIdAsync("group-1")).ReturnsAsync(new List<Tenant> { dev, prod });
            _repo.Setup(r => r.UpdateProjectAsync(It.IsAny<Tenant>())).Returns(Task.CompletedTask);

            var republished = new List<string>();
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>()))
                    .Callback<TenantCacheUpdateMessage>(m => republished.Add(m.TenantId))
                    .Returns(Task.CompletedTask);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "group-1",
                Resource = RepositoryNamed("repo-1")
            });

            response.IsSuccess.Should().BeTrue();
            response.Status.Should().Be(AssetMutationStatus.Added);

            dev.Applications.Single().Domain.Should().Be("https://dggggg-aaaaa.blocks.dev");
            dev.Applications.Single().DomainType.Should().Be(DomainType.PlatformSubdomain);
            prod.Applications.Single().Domain.Should().Be("https://pggggg-aaaaa.blocks.dev");
            dev.Applications.Single().CookieDomain.Should().Be("blocks.dev");
            prod.Applications.Single().CookieDomain.Should().Be("blocks.dev");

            // The allow-list is read from the tenant cache, so an environment that is saved but
            // not republished carries on refusing the host it was just given.
            republished.Should().BeEquivalentTo(new[] { "dev-1", "prod-1" });
        }

        [Fact]
        public async Task AddAssetAsync_DoesNotRegisterAHostTwice()
        {
            // Deleting a repository archives it and leaves Applications alone, so a repository
            // that is removed and added back arrives at a list that already holds its host.
            using var _ = new BlocksTestContext();
            EncodeSlugsPerInput(("repo-1", "aaaaa"), ("group-1", "ggggg"));

            var dev = TenantWith(new Applications
            {
                // Stored with the casing and trailing slash a hand-written entry can carry:
                // membership is decided on the normalized form, not the literal string.
                Domain = "https://DGGGGG-AAAAA.blocks.dev/",
                CookieDomain = "blocks.dev",
                IsDomainVerified = true,
                DomainType = DomainType.PlatformSubdomain
            });
            dev.TenantId = "dev-1";
            dev.Environment = "dev";

            var asset = new TenantAsset
            {
                TenantGroupId = "group-1",
                Resources = new List<Resource>
                {
                    new() { ResourceId = "repo-1", Name = "repo-1", Link = "https://git/repo-1", IsArchived = true }
                }
            };

            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("group-1")).ReturnsAsync(asset);
            _repo.Setup(r => r.SaveTenantAssetAsync(It.IsAny<TenantAsset>())).Returns(Task.CompletedTask);
            _repo.Setup(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>())).ReturnsAsync(1L);
            _repo.Setup(r => r.GetByGroupIdAsync("group-1")).ReturnsAsync(new List<Tenant> { dev });
            _repo.Setup(r => r.UpdateProjectAsync(It.IsAny<Tenant>())).Returns(Task.CompletedTask);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "group-1",
                Resource = RepositoryNamed("repo-1")
            });

            response.Status.Should().Be(AssetMutationStatus.Restored);
            dev.Applications.Should().ContainSingle("the host was already registered");
            _repo.Verify(r => r.UpdateProjectAsync(It.IsAny<Tenant>()), Times.Never);
        }

        [Fact]
        public async Task AddAssetAsync_RenamingARepositoryRegistersNothing()
        {
            // The generated host is derived from the resource id, not the name, so a rename
            // cannot produce a new one -- and must not write to every tenant in the group.
            using var _ = new BlocksTestContext();
            EncodeSlugsPerInput(("repo-1", "aaaaa"), ("group-1", "ggggg"));

            var dev = TenantWith(new Applications
            {
                Domain = "https://dggggg-aaaaa.blocks.dev",
                DomainType = DomainType.PlatformSubdomain
            });
            dev.TenantId = "dev-1";
            dev.Environment = "dev";

            var asset = new TenantAsset
            {
                TenantGroupId = "group-1",
                Resources = new List<Resource>
                {
                    new() { ResourceId = "repo-1", Name = "old-name", Link = "https://git/old" }
                }
            };

            _repo.Setup(r => r.GetTenantAssetByGroupIdAsync("group-1")).ReturnsAsync(asset);
            _repo.Setup(r => r.SaveTenantAssetAsync(It.IsAny<TenantAsset>())).Returns(Task.CompletedTask);
            _repo.Setup(r => r.SyncRepoResourceAsync(It.IsAny<AddAssetRequest>())).ReturnsAsync(1L);
            _repo.Setup(r => r.GetByGroupIdAsync("group-1")).ReturnsAsync(new List<Tenant> { dev });

            var response = await Service().AddAssetAsync(new AddAssetRequest
            {
                TenantGroupId = "group-1",
                Resource = new Resource { ResourceId = "repo-1", Name = "new-name", Link = "https://git/new" }
            });

            response.Status.Should().Be(AssetMutationStatus.Updated);
            _repo.Verify(r => r.UpdateProjectAsync(It.IsAny<Tenant>()), Times.Never);
            _tenants.Verify(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>()), Times.Never);
        }

        [Fact]
        public async Task GetAsync_WithholdsThePlatformsOwnHosts()
        {
            // IAM and Studio are in every tenant's list so their origins pass, but they belong to
            // the platform and no project can act on them. Showing them made every environment
            // look like it had two domains it did not.
            using var _ = new BlocksTestContext();

            var tenant = TenantWith(
                new Applications { Domain = "https://dabcde-aaaaa.blocks.dev", DomainType = DomainType.PlatformSubdomain },
                new Applications { Domain = "https://iam.blocks.dev", DomainType = DomainType.PlatformDefault },
                new Applications { Domain = "https://studio.blocks.dev", DomainType = DomainType.PlatformDefault },
                new Applications { Domain = "https://app.example.com", DomainType = DomainType.Custom },
                // Written before the type existed. Kept, because a project that has not been
                // backfilled must not lose its domains from the console.
                new Applications { Domain = "https://legacy.example.com" });
            tenant.TenantGroupId = "group-1";

            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _repo.Setup(r => r.GetBlocksGuidAsync("group-1")).ReturnsAsync((BlocksGuid?)null);
            _repo.Setup(r => r.GetOwnerUserIdAsync(It.IsAny<string>())).ReturnsAsync("owner-1");

            var response = await Service().GetAsync();

            response.Data.Applications.Select(a => a.Domain).Should().BeEquivalentTo(new[]
            {
                "https://dabcde-aaaaa.blocks.dev",
                "https://app.example.com",
                "https://legacy.example.com"
            });

            // The tenant itself keeps them -- they are what makes those origins pass.
            tenant.Applications.Should().HaveCount(5);
        }

        private static X509Certificate2 CreateSelfSignedCertificate()
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return request.CreateSelfSigned(System.DateTimeOffset.UtcNow.AddDays(-1), System.DateTimeOffset.UtcNow.AddDays(1));
        }
    }
}
