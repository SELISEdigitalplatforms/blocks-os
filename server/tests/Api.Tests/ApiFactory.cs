using System.Security.Claims;
using System.Text.Encodings.Web;
using Api.Composition;
using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using ReleaseDriver;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Api.Tests;

/// <summary>
/// The real Api (<c>Program.cs</c>) for tests: <c>BLOCKS_VAULT_TYPE=OnPrem</c> with the <c>BlocksSecret</c> values
/// (Genesis's OnPrem vault, also read by <c>CloudBuildSecret</c>) from environment variables, EphemeralMongo with a
/// seeded <c>blocks-secret-os-net-react</c> document and one tenant, Testcontainers Redis and RabbitMQ (<c>amqp</c>),
/// and a fake release driver (<see cref="SharedRegistrations.ReleaseDriver"/>).
/// <para>
/// One instance per test run (<see cref="ApiCollection"/>): Genesis keeps its secret and service name in statics, so
/// the host is built once. Environment variables are process-wide.
/// </para>
/// <para>
/// Authentication: Genesis's JWT bearer stays the default. A bearer token starting with <see cref="TestTokenPrefix"/>
/// is authenticated by <see cref="TestAuthHandler"/> instead (and passes <c>[ProtectedEndPoint]</c>), so tests can
/// reach protected endpoints without minting tenant-signed JWTs; any other token goes to Genesis unchanged.
/// </para>
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    /// <summary>The tenant's application domain; the test client calls the Api on this host.</summary>
    public const string TenantHost = "os.test";

    /// <summary>Another application of the same tenant (an allowed, cross-origin caller).</summary>
    public const string OtherOrigin = "https://studio.test";

    public const string TestTokenPrefix = "test.";
    public const string TestScheme = "Test";

    public const string RedisImage = "redis:7.4-alpine";
    public const string RabbitImage = "rabbitmq:3.13-alpine";

    private readonly RedisContainer _redis = new RedisBuilder(RedisImage).Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder(RabbitImage).Build();

    public string RootDatabaseName { get; } = "api_it_" + Guid.NewGuid().ToString("N")[..12];

    public string TenantId { get; } = Guid.NewGuid().ToString("N").ToUpperInvariant();

    public IMongoClient Mongo { get; } = new MongoClient(MongoIntegrationFixture.ConnectionString);

    public IMongoDatabase RootDatabase => Mongo.GetDatabase(RootDatabaseName);

    /// <summary>
    /// The seeded <c>blocks-secret-os-net-react</c> document's <c>Value</c>. The same values back the old os
    /// document in <c>ConfigParityTests</c> ("same fixtures").
    /// </summary>
    public static BsonDocument SecretDocumentValue { get; } = new()
    {
        {
            "FrontendRuntime", new BsonDocument
            {
                { "BLOCKS_API_BASE_URL", "https://os.test" },
                { "BLOCKS_IAM_BASE_URL", "https://iam.test" },
                { "BLOCKS_OS_CLIENT_ID", "os-client" },
            }
        },
        { "IamDomain", "https://iam.test" },
        { "NotificationServiceUrl", "https://logic.test/api/Notifier/SendSecretNotification" },
    };

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_redis.StartAsync(), _rabbit.StartAsync());

        await RootDatabase.GetCollection<BsonDocument>("KeyValueStores").InsertOneAsync(
            new BsonDocument { { "Key", ServiceSecretDocument.Key }, { "Value", SecretDocumentValue } });

        await RootDatabase.GetCollection<BsonDocument>("Tenants").InsertOneAsync(new BsonDocument
        {
            { "_id", TenantId },
            { "TenantId", TenantId },
            { "Name", "api-tests" },
            { "DBName", RootDatabaseName },
            { "DbConnectionString", MongoIntegrationFixture.ConnectionString },
            { "IsDisabled", false },
            { "IsRootTenant", false },
            {
                "Applications", new BsonArray
                {
                    new BsonDocument { { "Domain", "https://" + TenantHost }, { "IsDomainVerified", true } },
                    new BsonDocument { { "Domain", "http://" + TenantHost }, { "IsDomainVerified", true } },
                    new BsonDocument { { "Domain", OtherOrigin }, { "IsDomainVerified", true } },
                }
            },
            { "JwtTokenParameters", new BsonDocument { { "Issuer", "https://iam.test" } } },
        });

        foreach (var (key, value) in EnvironmentValues())
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        SharedRegistrations.ReleaseDriver = new FakeReleaseDriverRegistration();

        // Builds and starts the host.
        _ = Services;
    }

    /// <summary>The environment variables the Api is started with.</summary>
    public IReadOnlyDictionary<string, string> EnvironmentValues()
    {
        var mongo = MongoIntegrationFixture.ConnectionString;
        return new Dictionary<string, string>
        {
            ["BLOCKS_VAULT_TYPE"] = "OnPrem",
            // Blocks.Secrets reads the vault URL from the environment; nothing connects to it in these tests.
            ["KeyVault__KeyVaultUrl"] = "https://api-tests.vault.azure.net/",
            ["BlocksSecret__DatabaseConnectionString"] = mongo,
            ["BlocksSecret__RootDatabaseName"] = RootDatabaseName,
            ["BlocksSecret__CacheConnectionString"] = _redis.GetConnectionString(),
            ["BlocksSecret__MessageConnectionString"] = _rabbit.GetConnectionString(),
            ["BlocksSecret__LogConnectionString"] = mongo,
            ["BlocksSecret__LogDatabaseName"] = RootDatabaseName + "_log",
            ["BlocksSecret__TraceConnectionString"] = mongo,
            ["BlocksSecret__TraceDatabaseName"] = RootDatabaseName + "_trace",
            ["BlocksSecret__MetricConnectionString"] = mongo,
            ["BlocksSecret__MetricDatabaseName"] = RootDatabaseName + "_metric",
            // LMT archive storage (Azurite-style dev connection string; nothing connects to it in these tests).
            ["BlocksSecret__LmtBlobStorageConnectionString"] = "UseDevelopmentStorage=true",
            ["BlocksSecret__LmtMessageConnectionString"] = _rabbit.GetConnectionString(),
        };
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        try
        {
            await Mongo.DropDatabaseAsync(RootDatabaseName);
        }
        catch (MongoException)
        {
            // best effort
        }

        await Task.WhenAll(_redis.DisposeAsync().AsTask(), _rabbit.DisposeAsync().AsTask());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestScheme, _ => { });

            // The default schemes stay Genesis's JwtBearer, except for test tokens.
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                var genesis = options.DefaultAuthenticateScheme ?? options.DefaultScheme ?? "Bearer";
                options.AddScheme<SelectingHandler>("TestOrGenesis", null);
                SelectingHandler.Genesis = genesis;
                options.DefaultScheme = "TestOrGenesis";
                options.DefaultAuthenticateScheme = "TestOrGenesis";
                options.DefaultChallengeScheme = "TestOrGenesis";
                options.DefaultForbidScheme = "TestOrGenesis";
            });

            // Genesis's ProtectedEndpointAccessHandler fails a user without a stored grant; test users skip it.
            var genesisHandler = services.Single(d => d.ServiceType == typeof(IAuthorizationHandler)
                && d.ImplementationType?.Name == "ProtectedEndpointAccessHandler");
            services.Remove(genesisHandler);
            var genesisType = genesisHandler.ImplementationType!;
            services.Add(new ServiceDescriptor(
                typeof(IAuthorizationHandler),
                sp => new TestUserPassesProtectedEndPoint((IAuthorizationHandler)ActivatorUtilities.CreateInstance(sp, genesisType)),
                genesisHandler.Lifetime));
        });
    }

    /// <summary>A client calling the Api on the tenant's host (<c>http://os.test</c>), no redirects followed.</summary>
    public HttpClient CreateTenantClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("http://" + TenantHost),
        AllowAutoRedirect = false,
    });

    /// <summary>A token <see cref="TestAuthHandler"/> accepts.</summary>
    public static string TestToken(string userId = "user-1") => TestTokenPrefix + userId;
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Api";
}

/// <summary>Registers a stub <see cref="IReleaseDriverService"/> instead of the real release driver.</summary>
public sealed class FakeReleaseDriverRegistration : IReleaseDriverRegistration
{
    public int Calls { get; private set; }

    public Task RegisterAsync(IServiceCollection services, VaultType vaultType)
    {
        Calls++;
        services.AddScoped(_ => new Mock<IReleaseDriverService>().Object);
        return Task.CompletedTask;
    }
}

/// <summary>Sends test tokens to <see cref="TestAuthHandler"/> and everything else to Genesis's scheme.</summary>
internal sealed class SelectingHandler : IAuthenticationHandler
{
    public static string Genesis { get; set; } = "Bearer";

    private HttpContext _context = null!;
    private IAuthenticationService Auth => _context.RequestServices.GetRequiredService<IAuthenticationService>();

    private string Target =>
        _context.Request.Headers.Authorization.ToString() is { } header
        && header.StartsWith("Bearer " + ApiFactory.TestTokenPrefix, StringComparison.Ordinal)
            ? ApiFactory.TestScheme
            : Genesis;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        _context = context;
        return Task.CompletedTask;
    }

    public Task<AuthenticateResult> AuthenticateAsync() => Auth.AuthenticateAsync(_context, Target);

    public Task ChallengeAsync(AuthenticationProperties? properties) => Auth.ChallengeAsync(_context, Target, properties);

    public Task ForbidAsync(AuthenticationProperties? properties) => Auth.ForbidAsync(_context, Target, properties);
}

/// <summary>Authenticates <c>Bearer test.&lt;userId&gt;</c> as that user of the tenant the request resolved to.</summary>
internal sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ITenants tenants)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        const string prefix = "Bearer " + ApiFactory.TestTokenPrefix;
        if (!header.StartsWith(prefix, StringComparison.Ordinal))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var userId = header[prefix.Length..];
        var tenant = tenants.GetTenantByApplicationDomain(Request.Host.Host);
        var identity = new ClaimsIdentity(
        [
            new Claim(BlocksContext.USER_ID_CLAIM, userId),
            new Claim(BlocksContext.TENANT_ID_CLAIM, tenant?.TenantId ?? string.Empty),
        ], ApiFactory.TestScheme);

        var context = BlocksContext.CreateFromClaimsIdentity(identity);
        JwtBearerAuthenticationExtension.StoreBlocksContextInActivity(context);
        BlocksContext.SetContext(context);

        var principal = new ClaimsPrincipal(identity);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, ApiFactory.TestScheme)));
    }
}

/// <summary>
/// Wraps Genesis's <c>ProtectedEndpointAccessHandler</c>: a test user passes every <c>[ProtectedEndPoint]</c>;
/// anyone else gets Genesis's verdict.
/// </summary>
internal sealed class TestUserPassesProtectedEndPoint(IAuthorizationHandler genesis) : IAuthorizationHandler
{
    public Task HandleAsync(AuthorizationHandlerContext context)
    {
        if (context.User.Identity?.AuthenticationType != ApiFactory.TestScheme)
        {
            return genesis.HandleAsync(context);
        }

        foreach (var requirement in context.PendingRequirements.ToList())
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
