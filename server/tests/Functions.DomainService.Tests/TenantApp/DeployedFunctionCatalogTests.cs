using FluentAssertions;
using Functions.DomainService.TenantApp.Catalog;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The deployed functions the workflow editor lists: read from the live commit's settings. A function without a
    /// visibility is private (it needs a signed-in caller); access rules count only for private functions.
    /// </summary>
    public sealed class DeployedFunctionCatalogTests
    {
        private const string Tenant = "tenant-1";

        private static DeployedFunctionCatalog Catalog(string? deployedCommitId = "c1")
        {
            var tenants = new Mock<IFunctionAppTenantRepository>();
            tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, DeployedCommitId = deployedCommitId });
            var commits = new Mock<IWorkspaceCommitRepository>();
            commits.Setup(c => c.GetAsync(Tenant, "c1", It.IsAny<CancellationToken>())).ReturnsAsync(new WorkspaceCommitEntity
            {
                Id = "c1",
                Files =
                [
                    new WorkspaceFileRef { Path = "functions/orders.ts", Hash = "s1" },
                    new WorkspaceFileRef { Path = ".blocks/functions/orders.json", Hash = "h1" },
                    new WorkspaceFileRef { Path = "functions/shop/hello.ts", Hash = "s2" },
                    new WorkspaceFileRef { Path = ".blocks/functions/hello.json", Hash = "h2" },
                    new WorkspaceFileRef { Path = "functions/bare.ts", Hash = "s3" },
                    new WorkspaceFileRef { Path = "lib/index.ts", Hash = "s4" },
                ],
            });
            var blobs = new Mock<IWorkspaceBlobRepository>();
            blobs.Setup(b => b.GetManyAsync(Tenant, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, IEnumerable<string> hashes, CancellationToken _) => new Dictionary<string, string>
                {
                    ["h1"] = """{ "name": "Orders", "visibility": "private", "routes": [{ "method": "GET", "path": "/orders/:id" }], "access": { "roles": ["admin"], "permissions": [] } }""",
                    ["h2"] = """{ "visibility": "public", "triggers": ["http", "action"] }""",
                }.Where(p => hashes.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));
            return new DeployedFunctionCatalog(tenants.Object, commits.Object, blobs.Object);
        }

        [Fact]
        public async Task Lists_each_function_of_the_live_commit_with_visibility_access_and_routes()
        {
            var view = await Catalog().ListAsync(Tenant);

            view.CommitId.Should().Be("c1");
            view.Functions.Select(f => f.Id).Should().Equal("bare", "hello", "orders");
            var orders = view.Functions.Single(f => f.Id == "orders");
            orders.Name.Should().Be("Orders");
            orders.NeedsSignedInCaller.Should().BeTrue();
            orders.HasAccessRules.Should().BeTrue();
            orders.Access!.Roles.Should().Equal("admin");
            orders.Routes.Should().Equal(new FunctionRouteView("GET", "/orders/:id"));
        }

        [Fact]
        public async Task A_function_without_settings_is_private_http_with_no_access_rules()
        {
            var bare = (await Catalog().ListAsync(Tenant)).Functions.Single(f => f.Id == "bare");

            bare.NeedsSignedInCaller.Should().BeTrue();
            bare.HasAccessRules.Should().BeFalse();
            bare.CanBeCalledOverHttp.Should().BeTrue();
        }

        [Fact]
        public async Task A_public_function_needs_no_signed_in_caller()
        {
            var hello = (await Catalog().ListAsync(Tenant)).Functions.Single(f => f.Id == "hello");

            hello.NeedsSignedInCaller.Should().BeFalse();
            hello.Access.Should().BeNull();
        }

        [Fact]
        public async Task Nothing_deployed_gives_an_empty_list()
        {
            var view = await Catalog(deployedCommitId: null).ListAsync(Tenant);

            view.CommitId.Should().BeNull();
            view.Functions.Should().BeEmpty();
        }
    }
}
