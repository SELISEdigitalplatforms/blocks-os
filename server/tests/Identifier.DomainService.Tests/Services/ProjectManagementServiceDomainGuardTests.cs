using System.Collections.Generic;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Entities;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// The domain guard in <see cref="ProjectManagementService.UpdateProjectAsync"/> (spec #330 §6.3): deleting a
    /// domain, or moving it to another host, is refused while a repository of the project uses it, and when that
    /// cannot be checked. A refusal changes, saves and sends nothing.
    /// </summary>
    public partial class ProjectManagementServiceTests
    {
        private const string GuardedDomain = "https://asif.example.online";

        private Tenant GuardedTenant()
        {
            var tenant = TenantWith(new Applications
            {
                Domain = GuardedDomain,
                CookieDomain = "example.online",
                IsDomainVerified = true,
                DomainType = DomainType.Custom
            });
            _repo.Setup(r => r.GetByTenantIdAsync(It.IsAny<string>())).ReturnsAsync(tenant);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>())).Returns(Task.CompletedTask);
            return tenant;
        }

        private void UsageAnswers(RepositoryDomainUsageResult result) =>
            _domainUsage.Setup(u => u.GetUsageAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(result);

        private static UpdateProjectRequest DeleteRequest() => new()
        {
            Action = ApplicationAction.Delete,
            ApplicationDomain = GuardedDomain,
            DeleteSharedApiHost = true
        };

        private static UpdateProjectRequest MoveHostRequest() => new()
        {
            Action = ApplicationAction.Edit,
            ApplicationDomain = GuardedDomain,
            Application = new Application { Domain = "https://asif2.example.online", CookieDomain = "example.online" }
        };

        // C9: nothing changed, saved, cached or torn down.
        private void VerifyNothingChanged(Tenant tenant)
        {
            tenant.Applications.Should().ContainSingle().Which.Domain.Should().Be(GuardedDomain);
            _repo.Verify(r => r.UpdateProjectAsync(It.IsAny<Tenant>()), Times.Never);
            _tenants.Verify(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>()), Times.Never);
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()), Times.Never);
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteOfADomainARepositoryUses_IsRefused_NamingTheRepository()
        {
            // H10, C9, C11, P4
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();
            UsageAnswers(new RepositoryDomainUsageResult(Checked: true, InUse: true, RepoName: "org/app"));

            var response = await Service().UpdateProjectAsync(DeleteRequest());

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(
                "domain_used_by_repository",
                "https://asif.example.online is a custom domain of org/app. Deleting it removes its proxy site and certificate, so that app would go offline. Remove it from the repository first, then delete it here."));
            _domainUsage.Verify(u => u.GetUsageAsync("t1", GuardedDomain), Times.Once);
            _domainUsage.VerifyNoOtherCalls();
            VerifyNothingChanged(tenant);
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteWhenTheUsageCannotBeChecked_IsRefused_FailingClosed()
        {
            // C8, C9
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();
            UsageAnswers(new RepositoryDomainUsageResult(Checked: false, InUse: false, RepoName: null));

            var response = await Service().UpdateProjectAsync(DeleteRequest());

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(
                "domain_usage_check_failed", "Couldn't check whether a repository uses this domain. Try again."));
            _domainUsage.Verify(u => u.GetUsageAsync("t1", GuardedDomain), Times.Once);
            VerifyNothingChanged(tenant);
        }

        [Fact]
        public async Task UpdateProjectAsync_EditMovingTheHostOfADomainARepositoryUses_IsRefused()
        {
            // Example 12, C9, C11, P4
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();
            UsageAnswers(new RepositoryDomainUsageResult(Checked: true, InUse: true, RepoName: "org/app"));

            var response = await Service().UpdateProjectAsync(MoveHostRequest());

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("domain_used_by_repository")
                .WhoseValue.Should().StartWith("https://asif.example.online is a custom domain of org/app.");
            _domainUsage.Verify(u => u.GetUsageAsync("t1", GuardedDomain), Times.Once);
            VerifyNothingChanged(tenant);
            tenant.Applications[0].CookieDomain.Should().Be("example.online");
        }

        [Fact]
        public async Task UpdateProjectAsync_EditMovingTheHostWhenTheUsageCannotBeChecked_IsRefused()
        {
            // C8
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();
            UsageAnswers(new RepositoryDomainUsageResult(Checked: false, InUse: false, RepoName: null));

            var response = await Service().UpdateProjectAsync(MoveHostRequest());

            response.Errors.Should().ContainKey("domain_usage_check_failed");
            VerifyNothingChanged(tenant);
        }

        [Fact]
        public async Task UpdateProjectAsync_DeleteOfADomainNoRepositoryUses_DeletesAsToday_AfterOneLookup()
        {
            // H11, G4, P4
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();

            var response = await Service().UpdateProjectAsync(DeleteRequest());

            response.IsSuccess.Should().BeTrue();
            tenant.Applications.Should().BeEmpty();
            _domainUsage.Verify(u => u.GetUsageAsync("t1", GuardedDomain), Times.Once);
            _domainUsage.VerifyNoOtherCalls();
            _repo.Verify(r => r.UpdateProjectAsync(tenant), Times.Once);
            _messageClient.Verify(m => m.SendToConsumerAsync(It.Is<ConsumerMessage<DisableDomainBindingRequest>>(
                c => c.Payload.Domain == GuardedDomain && c.Payload.DeleteCertificate)), Times.Once);
        }

        [Fact]
        public async Task UpdateProjectAsync_EditMovingTheHostOfADomainNoRepositoryUses_SavesAfterOneLookup()
        {
            // P4
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();

            var response = await Service().UpdateProjectAsync(MoveHostRequest());

            response.IsSuccess.Should().BeTrue();
            tenant.Applications[0].Domain.Should().Be("https://asif2.example.online");
            _domainUsage.Verify(u => u.GetUsageAsync("t1", GuardedDomain), Times.Once);
            _domainUsage.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task UpdateProjectAsync_Add_MakesNoUsageLookup()
        {
            // C10, P3 (example 14)
            using var _ = new BlocksTestContext();
            GuardedTenant();

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Add,
                Application = new Application { Domain = "https://new.example.online", CookieDomain = "example.online" }
            });

            response.IsSuccess.Should().BeTrue();
            _domainUsage.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData(GuardedDomain)]
        // The same host in another spelling: the vhost stays in use, so nothing is released.
        [InlineData("HTTPS://Asif.Example.Online/")]
        public async Task UpdateProjectAsync_EditKeepingTheHost_MakesNoUsageLookup(string sameHost)
        {
            // C10, P3 (example 13)
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();
            UsageAnswers(new RepositoryDomainUsageResult(Checked: true, InUse: true, RepoName: "org/app"));

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = GuardedDomain,
                Application = new Application { Domain = sameHost, CookieDomain = "asif.example.online" }
            });

            response.IsSuccess.Should().BeTrue();
            tenant.Applications[0].CookieDomain.Should().Be("asif.example.online");
            _domainUsage.VerifyNoOtherCalls();
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DisableDomainBindingRequest>>()), Times.Never);
        }

        [Fact]
        public async Task UpdateProjectAsync_DomainOfAnotherProject_IsRefusedAsToday_WithoutAUsageLookup()
        {
            // C14
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();
            _repo.Setup(r => r.IsCustomDomainVerifiedByAnotherProjectAsync("taken.example.online", "t1")).ReturnsAsync(true);

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = ApplicationAction.Edit,
                ApplicationDomain = GuardedDomain,
                Application = new Application { Domain = "https://taken.example.online", CookieDomain = "example.online" }
            });

            response.Errors.Should().ContainSingle().Which.Key.Should().Be("domain_in_use");
            _domainUsage.VerifyNoOtherCalls();
            VerifyNothingChanged(tenant);
        }

        [Theory]
        [InlineData(ApplicationAction.Delete)]
        [InlineData(ApplicationAction.Edit)]
        public async Task UpdateProjectAsync_UnknownApplication_IsRefusedAsToday_WithoutAUsageLookup(ApplicationAction action)
        {
            // Only a domain the project holds can be released; a spelling it does not hold matches nothing.
            using var _ = new BlocksTestContext();
            var tenant = GuardedTenant();

            var response = await Service().UpdateProjectAsync(new UpdateProjectRequest
            {
                Action = action,
                ApplicationDomain = "https://ASIF.example.online",
                Application = new Application { Domain = "https://other.example.online", CookieDomain = "example.online" }
            });

            response.Errors.Should().ContainKey("application_not_found");
            _domainUsage.VerifyNoOtherCalls();
            VerifyNothingChanged(tenant);
        }

        [Fact]
        public async Task NoRepositoryDomainUsage_AnswersCheckedAndNotInUse()
        {
            var usage = await new NoRepositoryDomainUsage().GetUsageAsync("t1", GuardedDomain);

            usage.Should().Be(new RepositoryDomainUsageResult(Checked: true, InUse: false, RepoName: null));
        }

        [Fact]
        public void AddApplicationServices_WithoutAPriorRegistration_RegistersTheNoOpUsage()
        {
            // H13: the Worker's composition.
            var services = new ServiceCollection();

            services.AddApplicationServices();

            services.Should().ContainSingle(d => d.ServiceType == typeof(IRepositoryDomainUsage))
                .Which.Should().Match<ServiceDescriptor>(d =>
                    d.ImplementationType == typeof(NoRepositoryDomainUsage) && d.Lifetime == ServiceLifetime.Singleton);
        }

        [Fact]
        public void AddApplicationServices_KeepsAnEarlierUsageRegistration()
        {
            // H13: the Api registers its adapter first.
            var services = new ServiceCollection();
            var earlier = Mock.Of<IRepositoryDomainUsage>();
            services.AddSingleton(earlier);

            services.AddApplicationServices();

            services.Should().ContainSingle(d => d.ServiceType == typeof(IRepositoryDomainUsage))
                .Which.ImplementationInstance.Should().BeSameAs(earlier);
        }
    }
}
