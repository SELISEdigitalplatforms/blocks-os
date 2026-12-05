using Blocks.Genesis;
using FluentAssertions;
using Moq;
using Proxy.DomainService.Access;
using Proxy.DomainService.Repositories;

namespace Proxy.DomainService.Tests
{
    /// <summary>
    /// The caller's own role grants for the permissions a migrated function's rule asks (POST functionapp/caller/role-permissions):
    /// only the caller's tenant, roles and organization are read, and the answer never holds a permission that was not asked.
    /// </summary>
    public sealed class CallerRolePermissionsTests
    {
        private const string Tenant = "tenant-1";
        private const string Read = "orders::read";
        private const string Write = "orders::write";

        private readonly Mock<IPermissionRepository> _repo = new();

        private CallerRolePermissions Service() => new(_repo.Object);

        private static BlocksContext Caller(string[] roles, string org = "org-1")
            => BlocksContext.Create(Tenant, roles, "u-1", true, null, org, DateTime.MinValue, null, [], null, null, null, null, Tenant);

        [Fact]
        public async Task Granted_ReadsTheCallersOwnTenantRolesAndOrganization_AndReturnsOnlyAskedNames()
        {
            _repo.Setup(r => r.GetRolePermissionsAsync(Tenant, It.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(new[] { "editor" })), "org-1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([Write, "admin::all", Write]);

            var view = await Service().GrantedAsync(Caller(["editor", "editor", " "]), [Write, Read]);

            view.Granted.Should().Equal(Write);
        }

        [Fact]
        public async Task NoRolesNoCallerOrNothingAsked_ReadsNothing()
        {
            (await Service().GrantedAsync(Caller([]), [Read])).Granted.Should().BeEmpty();
            (await Service().GrantedAsync(null, [Read])).Granted.Should().BeEmpty();
            (await Service().GrantedAsync(Caller(["editor"]), [])).Granted.Should().BeEmpty();
            _repo.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task OverLongNamesAreDropped_AndAtMostFiftyAreAsked()
        {
            IReadOnlyCollection<string>? asked = null;
            _repo.Setup(r => r.GetRolePermissionsAsync(Tenant, It.IsAny<IReadOnlyCollection<string>>(), "org-1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .Callback<string, IReadOnlyCollection<string>, string?, IReadOnlyCollection<string>, CancellationToken>((_, _, _, p, _) => asked = p)
                .ReturnsAsync([]);
            var names = Enumerable.Range(0, 60).Select(i => $"p{i}").Prepend(new string('x', CallerRolePermissions.MaxPermissionChars + 1)).ToList();

            await Service().GrantedAsync(Caller(["editor"]), names);

            asked.Should().HaveCount(CallerRolePermissions.MaxPermissions).And.NotContain(n => n.Length > CallerRolePermissions.MaxPermissionChars);
        }
    }
}
