using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// One tenant = one database: the pods' DB login is on the tenant's own <c>Tenants.DBName</c>, never on a separate
    /// function database.
    /// </summary>
    public sealed class TenantDatabaseLoginTests
    {
        private static MongoTenantLoginIssuer Issuer(string? dbName)
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantDatabaseConnectionString("T1")).Returns((dbName, "mongodb://tenant-server/"));
            var options = Options.Create(new FunctionAppOptions());
            options.Value.Mongo.Url = "mongodb://pods/";
            return new MongoTenantLoginIssuer(Mock.Of<IDbContextProvider>(), tenants.Object, options);
        }

        [Fact]
        public void LoginDatabaseIsTheTenantDatabase()
        {
            Issuer("project_db_t1").DatabaseOf("T1").Should().Be("project_db_t1");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void TenantWithoutDatabaseNameGetsNoLogin(string? dbName)
        {
            var act = () => Issuer(dbName).DatabaseOf("T1");
            act.Should().Throw<FunctionAppException>();
        }

        [Theory]
        [InlineData("admin")]
        [InlineData("Config")]
        [InlineData("local")]
        public void ReservedDatabaseNameIsRefused(string dbName)
        {
            var act = () => Issuer(dbName).DatabaseOf("T1");
            act.Should().Throw<FunctionAppException>();
        }
    }
}
