using System.Security.Claims;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin.Access;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static Identifier.DomainService.Tests.PlatformAdmin.PlatformAdminTestContext;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>
    /// <see cref="RootTenantGuardAttribute"/>: which requests count as acting on the root tenant, and which of those get
    /// in. Every caller below already passed the endpoint's own <c>[ProtectedEndPoint]</c>; the guard decides on top.
    /// </summary>
    public class RootTenantGuardTests
    {
        private static PlatformAdminAccess NewAccess(Mock<ITenants>? tenants = null) =>
            new((tenants ?? Tenants()).Object, Mock.Of<IDbContextProvider>(), NullLogger<PlatformAdminAccess>.Instance);

        private static async Task<AuthorizationHandlerContext> RunAsync(IPlatformAdminAccess access)
        {
            var context = new AuthorizationHandlerContext([new RootTenantGuardRequirement()], new ClaimsPrincipal(), resource: null);
            await new RootTenantGuardAuthorizationHandler(access, NullLogger<RootTenantGuardAuthorizationHandler>.Instance)
                .HandleAsync(context);
            return context;
        }

        // ---- TargetsRootTenant: the token's tenant decides ----

        [Fact]
        public void A_plain_console_token_targets_the_root_tenant()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId, impersonated: false);

            NewAccess().TargetsRootTenant().Should().BeTrue();
        }

        [Fact]
        public void A_user_impersonated_into_their_own_project_does_not_target_the_root_tenant()
        {
            using var _ = new PlatformAdminTestContext(CustomerTenantId, originalTenantId: RootTenantId);

            NewAccess().TargetsRootTenant().Should().BeFalse();
        }

        [Fact]
        public void A_construct_app_token_of_its_own_project_does_not_target_the_root_tenant()
        {
            using var _ = new PlatformAdminTestContext(CustomerTenantId, impersonated: false);

            NewAccess().TargetsRootTenant().Should().BeFalse();
        }

        [Fact]
        public void An_unknown_tenant_or_no_context_does_not_target_the_root_tenant()
        {
            using (new PlatformAdminTestContext("UNKNOWN000000000000000000000001", impersonated: false))
            {
                NewAccess().TargetsRootTenant().Should().BeFalse();
            }

            BlocksContext.ClearContext();
            NewAccess().TargetsRootTenant().Should().BeFalse();
        }

        [Fact]
        public void A_failed_tenant_lookup_counts_as_the_root_tenant()
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Throws(new InvalidOperationException("down"));
            using var _ = new PlatformAdminTestContext(CustomerTenantId, impersonated: false);

            NewAccess(tenants).TargetsRootTenant().Should().BeTrue();
        }

        // ---- The guard, with the real access check ----

        [Fact]
        public async Task A_plain_console_token_on_the_root_tenant_is_refused()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId, impersonated: false, roles: ["clouduser"]);

            var result = await RunAsync(NewAccess());

            result.HasSucceeded.Should().BeFalse();
            result.FailureReasons.Should().ContainSingle(r => r.Message == nameof(PlatformAdminAccessOutcome.NotImpersonated));
        }

        [Fact]
        public async Task A_root_project_member_impersonated_into_root_gets_in()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId, roles: ["clouduser"]);

            (await RunAsync(NewAccess())).HasSucceeded.Should().BeTrue();
        }

        [Fact]
        public async Task A_user_impersonated_into_their_own_project_is_let_through()
        {
            using var _ = new PlatformAdminTestContext(CustomerTenantId, originalTenantId: RootTenantId, roles: ["clouduser"]);

            (await RunAsync(NewAccess())).HasSucceeded.Should().BeTrue();
        }

        [Fact]
        public async Task A_construct_app_token_of_its_own_project_is_let_through()
        {
            using var _ = new PlatformAdminTestContext(CustomerTenantId, impersonated: false, roles: ["clouduser"]);

            (await RunAsync(NewAccess())).HasSucceeded.Should().BeTrue();
        }

        [Fact]
        public async Task A_root_token_signed_by_another_tenant_is_refused()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId, originalTenantId: CustomerTenantId, roles: ["cloudadmin"]);

            var result = await RunAsync(NewAccess());

            result.HasSucceeded.Should().BeFalse();
            result.FailureReasons.Should().ContainSingle(r => r.Message == nameof(PlatformAdminAccessOutcome.SigningTenantNotRoot));
        }

        [Fact]
        public async Task A_failed_tenant_lookup_is_refused()
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Throws(new InvalidOperationException("down"));
            using var _ = new PlatformAdminTestContext(CustomerTenantId, originalTenantId: RootTenantId, roles: ["clouduser"]);

            var result = await RunAsync(NewAccess(tenants));

            result.HasSucceeded.Should().BeFalse();
            result.FailureReasons.Should().ContainSingle(r => r.Message == nameof(PlatformAdminAccessOutcome.TenantLookupFailed));
        }

        [Fact]
        public async Task A_request_on_another_tenant_is_never_checked_for_root_access()
        {
            var access = new Mock<IPlatformAdminAccess>();
            access.Setup(a => a.TargetsRootTenant()).Returns(false);

            (await RunAsync(access.Object)).HasSucceeded.Should().BeTrue();
            access.Verify(a => a.Evaluate(), Times.Never);
        }

        [Fact]
        public void The_attribute_points_at_the_guard_policy_and_fits_a_class_or_an_action()
        {
            new RootTenantGuardAttribute().Policy.Should().Be(RootTenantGuardPolicy.Name);
            typeof(RootTenantGuardAttribute).GetCustomAttributes(typeof(AttributeUsageAttribute), false)
                .Cast<AttributeUsageAttribute>().Single().ValidOn.Should().Be(AttributeTargets.Class | AttributeTargets.Method);
        }
    }
}
