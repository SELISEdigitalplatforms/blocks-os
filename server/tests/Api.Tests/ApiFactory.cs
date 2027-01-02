using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using Api.Composition;
using BillingDriver;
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
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using ReleaseDriver;
using StackExchange.Redis;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Api.Tests;

/// <summary>
/// The real Api (<c>Program.cs</c>) for tests: <c>BLOCKS_VAULT_TYPE=OnPrem</c> with the <c>BlocksSecret</c> values
/// (Genesis's OnPrem vault, also read by <c>CloudBuildSecret</c>) from environment variables, EphemeralMongo with a
/// seeded <c>blocks-secret-os-net-react</c> document and one tenant, Testcontainers Redis and RabbitMQ (<c>amqp</c>),
/// a fake release driver (<c>SharedRegistrations.ReleaseDriver</c>) and a web root in a temp folder holding a stub
/// console shell (<see cref="WebRoot"/>), so no test writes into the source tree.
/// <para>
/// One instance per test run (<see cref="ApiCollection"/>): Genesis keeps its secret and service name in statics, so
/// the host is built once. Environment variables are process-wide; the previous values (and the release driver seam)
/// are put back in <see cref="DisposeAsync"/>.
/// </para>
/// <para>
/// Authentication: Genesis's JWT bearer stays the default. The tenant has a self-signed signing certificate (cached
/// in Redis where Genesis looks first, <c>tetocertpublic::&lt;tenant&gt;</c>), and <see cref="IssueJwt"/> mints RS256
/// tokens Genesis accepts. A bearer token starting with <see cref="TestTokenPrefix"/> is authenticated by
/// <see cref="TestAuthHandler"/> instead (and passes <c>[ProtectedEndPoint]</c>), so tests can reach protected
/// endpoints without stored grants. Every request records which scheme authenticated it
/// (<see cref="AuthenticatedBy"/>, keyed by the <see cref="ProbeHeader"/> header).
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

    /// <summary>A request header whose value keys <see cref="AuthenticatedBy"/>.</summary>
    public const string ProbeHeader = "X-Test-Probe";

    public const string JwtIssuer = "https://iam.test";
    public const string JwtAudience = "https://os.test";
    private const string CertificatePassword = "api-tests";

    public const string RedisImage = "redis:7.4-alpine";
    public const string RabbitImage = "rabbitmq:3.13-alpine";

    /// <summary>The stub console shell: the runtime placeholders the Api rewrites, and the style nonce placeholder.</summary>
    public const string StubIndexHtml =
        "<!doctype html><html><head><meta name=\"csp-nonce\" content=\"__CSP_STYLE_NONCE__\"></head>"
        + "<body data-client=\"__BLOCKS_OS_CLIENT_ID__\" data-api=\"__BLOCKS_API_BASE_URL__\"></body></html>";

    private readonly RedisContainer _redis = new RedisBuilder(RedisImage).Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder(RabbitImage).Build();
    private readonly Dictionary<string, string?> _previousEnvironment = new(StringComparer.Ordinal);
    private IReleaseDriverRegistration? _previousReleaseDriver;
    private IBillingDriverRegistration? _previousBilling;
    private X509Certificate2? _signingCertificate;

    public string RootDatabaseName { get; } = "api_it_" + Guid.NewGuid().ToString("N")[..12];

    // Starts with a letter: the data gateway names a tenant's GraphQL schema after the id, and a GraphQL name cannot start with a digit.
    public string TenantId { get; } = "A" + Guid.NewGuid().ToString("N")[1..].ToUpperInvariant();

    public IMongoClient Mongo { get; } = new MongoClient(MongoIntegrationFixture.ConnectionString);

    public IMongoDatabase RootDatabase => Mongo.GetDatabase(RootDatabaseName);

    /// <summary>The Api's web root: a temp folder with <see cref="StubIndexHtml"/> as <c>index.html</c>.</summary>
    public string WebRoot { get; } = Path.Combine(Path.GetTempPath(), "api-tests-wwwroot-" + Guid.NewGuid().ToString("N")[..12]);

    /// <summary>The service registrations as Program left them (before the test overrides).</summary>
    public IReadOnlyList<ServiceDescriptor> ServiceDescriptors { get; private set; } = [];

    /// <summary>Probe value → the scheme that authenticated that request (<c>Bearer</c> or <see cref="TestScheme"/>).</summary>
    public static ConcurrentDictionary<string, string> AuthenticatedBy { get; } = new(StringComparer.Ordinal);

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
        // data: test values only (never real secrets); the GraphQL deprecation announced on /api/data/gateway.
        { "ChatGptEncryptedSecret", "test-encrypted-secret" },
        { "ChatGptEncryptionKey", "test-encryption-key" },
        {
            "DataGateway", new BsonDocument
            {
                { "GraphQL", new BsonDocument
                    {
                        { "DeprecatedSince", "2026-01-01T00:00:00Z" },
                        { "SunsetDate", "2027-01-01T00:00:00Z" },
                        { "MigrationGuideUrl", "https://docs.example.test/gateway-rest" },
                    } },
            }
        },
        { "NotificationServiceUrl", "https://logic.test/api/Notifier/SendSecretNotification" },
    };

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_redis.StartAsync(), _rabbit.StartAsync());

        Directory.CreateDirectory(WebRoot);
        await File.WriteAllTextAsync(Path.Combine(WebRoot, "index.html"), StubIndexHtml);

        _signingCertificate = CreateSigningCertificate();

        // The service document, with the HostSecretTests markers (a root marker and one value per area), and the five
        // old documents (KeyValueStores and the legacy Secrets collection), each with a marker the Api must never load.
        var serviceDocument = new BsonDocument(SecretDocumentValue)
        {
            { HostSecretMarkers.ServiceMarkerKey, HostSecretMarkers.ServiceMarkerValue },
            { "Areas", HostSecretMarkers.AreaValues },
        };
        await RootDatabase.GetCollection<BsonDocument>("KeyValueStores").InsertOneAsync(
            new BsonDocument { { "Key", ServiceSecretDocument.Key }, { "Value", serviceDocument } });
        foreach (var name in HostSecretMarkers.OldDocuments)
        {
            await RootDatabase.GetCollection<BsonDocument>("KeyValueStores").InsertOneAsync(
                new BsonDocument { { "Key", name }, { "Value", new BsonDocument { { HostSecretMarkers.OldMarkerPrefix + name, "x" } } } });
            await RootDatabase.GetCollection<BsonDocument>("Secrets").InsertOneAsync(
                new BsonDocument { { "SecretKey", name }, { "KeyPairs", new BsonDocument { { HostSecretMarkers.OldMarkerPrefix + name, "x" } } } });
        }

        // The member access check's list document for this service (Api.Tests.Os.Controllers.MemberAccessTestList).
        await RootDatabase.GetCollection<BsonDocument>("KeyValueStores").InsertOneAsync(
            new BsonDocument { { "_id", Guid.NewGuid().ToString("N") }, { "Key", ProjectFeatureGuards.Key(Os.Controllers.MemberAccessTestList.ServiceName) }, { "Value", Os.Controllers.MemberAccessTestList.Document() } });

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
            {
                "JwtTokenParameters", new BsonDocument
                {
                    { "Issuer", JwtIssuer },
                    { "Audiences", new BsonArray { JwtAudience } },
                    // Never fetched: Genesis reads the certificate from Redis first (seeded below).
                    { "PublicCertificatePath", "https://iam.test/certificates/api-tests.pfx" },
                    { "PublicCertificatePassword", CertificatePassword },
                    { "PrivateCertificatePassword", CertificatePassword },
                    { "IssueDate", DateTime.UtcNow.AddDays(-1) },
                }
            },
        });

        // Where Genesis looks first for the tenant's token-signing certificate (BlocksConstants, internal).
        await using (var redis = await ConnectionMultiplexer.ConnectAsync(_redis.GetConnectionString()))
        {
            await redis.GetDatabase().StringSetAsync(
                "tetocertpublic::" + TenantId,
                _signingCertificate.Export(X509ContentType.Pkcs12, CertificatePassword));
        }

        // The machine may set its own KeyVault__* variables (a developer VM does); the live Api must see only the test's.
        var testValues = EnvironmentValues();
        foreach (var key in Environment.GetEnvironmentVariables().Keys.Cast<string>()
                     .Where(k => k.StartsWith("KeyVault__", StringComparison.OrdinalIgnoreCase) && !testValues.ContainsKey(k)).ToList())
        {
            _previousEnvironment[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, null);
        }

        foreach (var (key, value) in testValues)
        {
            _previousEnvironment[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, value);
        }

        _previousReleaseDriver = SharedRegistrations.ReleaseDriver;
        SharedRegistrations.ReleaseDriver = new FakeReleaseDriverRegistration();
        _previousBilling = SharedRegistrations.Billing;
        SharedRegistrations.Billing = new FakeBillingDriverRegistration();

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

    /// <summary>An RS256 token signed with the tenant's certificate, as IAM would issue it.</summary>
    public string IssueJwt(string userId = "jwt-user-1", IEnumerable<string>? permissions = null)
    {
        var credentials = new X509SigningCredentials(_signingCertificate!, SecurityAlgorithms.RsaSha256);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = JwtIssuer,
            Audience = JwtAudience,
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = credentials,
            Subject = new ClaimsIdentity(
            [
                new Claim(BlocksContext.SUBJECT_CLAIM, userId),
                new Claim(BlocksContext.USER_ID_CLAIM, userId),
                new Claim(BlocksContext.TENANT_ID_CLAIM, TenantId),
                .. (permissions ?? []).Select(p => new Claim(BlocksContext.PERMISSION_CLAIM, p)),
            ]),
        };

        return new JwtSecurityTokenHandler().CreateEncodedJwt(descriptor);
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

        foreach (var (key, value) in _previousEnvironment)
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        if (_previousReleaseDriver is not null)
        {
            SharedRegistrations.ReleaseDriver = _previousReleaseDriver;
        }

        if (_previousBilling is not null)
        {
            SharedRegistrations.Billing = _previousBilling;
        }

        _signingCertificate?.Dispose();
        try
        {
            Directory.Delete(WebRoot, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseWebRoot(WebRoot);
        builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });

        builder.ConfigureTestServices(services =>
        {
            ServiceDescriptors = services.ToList();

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

            // Services a logic test may answer for while it runs (TestOverrides.Use), and the SES receiver's outbound
            // clients, which only ever reach RecordingHandler (never the network).
            TestOverrides.Wrap<DomainService.Notification.INotificationService>(services);
            // os Notification/Gets binding (Api.Tests.Os.Notifications.NotificationGetsContractTests).
            TestOverrides.Wrap<Configuration.DomainService.Shared.Services.IConfigurationService>(services);
            // [RootTenantGuard] (Api.Tests.Os.Controllers.RootTenantGuardPipelineTests): the test tenant
            // is not root, so a test stands in for the access check to see the guard refuse a root caller.
            TestOverrides.Wrap<Identifier.DomainService.PlatformAdmin.Access.IPlatformAdminAccess>(services);
            // Genesis's root tenant guard (Genesis.OS 4.7.2; Api.Tests.Os.Controllers.GenesisRootTenantGuardTests) runs in
            // Enforce here, so a test can see it refuse. It only acts on the root tenant and the test tenant is not root,
            // so no other test is affected; a test stands in for the tenant lookup to make the test tenant root.
            services.RemoveAll<RootTenantGuardSettings>();
            services.AddSingleton(new RootTenantGuardSettings(RootTenantGuardMode.Enforce, "test"));
            TestOverrides.Wrap<ITenants>(services);
            // Genesis's member access check (Genesis.OS 4.7.5; Api.Tests.Os.Controllers.MemberAccessPipelineTests) runs in
            // Enforce here, with the small list document seeded in InitializeAsync. It only acts on environment sessions
            // (impersonated tokens), which no other test sends, so no other test is affected.
            services.RemoveAll<MemberAccessSettings>();
            services.AddSingleton(new MemberAccessSettings(MemberAccessMode.Enforce, "test"));
            services.AddHttpClient(Mail.DomainService.Ses.SnsEventProcessor.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => RecordingHandler.Instance);
            services.AddHttpClient(Mail.DomainService.Ses.HttpSnsCertificateSource.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => RecordingHandler.Instance);
            // The captcha check's call to Google (Genesis's client "Blocks.ApiVerification.Captcha"; blocks-os#653,
            // Api.Tests.Os.ApiVerification.ApiVerificationV3HostTests) is answered by a stub, never the network, and
            // the secret store may be answered by a test (TestOverrides.Use) for the check's secret read.
            services.AddHttpClient(Os.ApiVerification.CaptchaProviderStub.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Os.ApiVerification.CaptchaProviderStub.Instance);
            TestOverrides.Wrap<Blocks.Secrets.ISecretService>(services);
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

    /// <summary>The marker after <see cref="TestTokenPrefix"/> that makes a test token an environment session.</summary>
    public const string EnvironmentSessionMarker = "env.";

    /// <summary>A test token for an environment session (impersonated) of <paramref name="userId"/> in the test tenant.</summary>
    public static string EnvironmentTestToken(string userId) => TestTokenPrefix + EnvironmentSessionMarker + userId;

    private static X509Certificate2 CreateSigningCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=api-tests-token-signing", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12, CertificatePassword), CertificatePassword);
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Api";
}

/// <summary>
/// Registers a stub <see cref="IReleaseDriverService"/> instead of the real release driver: one shared mock
/// (<see cref="Driver"/>), so a test can set up what the driver answers and see what it was asked (and must reset it).
/// </summary>
public sealed class FakeReleaseDriverRegistration : IReleaseDriverRegistration
{
    public static Mock<IReleaseDriverService> Driver { get; } = new();

    public int Calls { get; private set; }

    public Task RegisterAsync(IServiceCollection services, VaultType vaultType)
    {
        Calls++;
        services.AddScoped(_ => Driver.Object);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Registers a stub <see cref="IBillingDriverService"/> instead of billing (one shared mock, <see cref="Driver"/>) and starts
/// nothing: the Api's tests never reach MongoDB through billing.
/// </summary>
public sealed class FakeBillingDriverRegistration : IBillingDriverRegistration
{
    public static Mock<IBillingDriverService> Driver { get; } = new();

    public int Calls { get; private set; }

    public int Starts { get; private set; }

    public Task RegisterAsync(IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        Calls++;
        services.AddScoped(_ => Driver.Object);
        return Task.CompletedTask;
    }

    public Task StartAsync(IServiceProvider services)
    {
        Starts++;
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

    public async Task<AuthenticateResult> AuthenticateAsync()
    {
        var target = Target;
        var result = await Auth.AuthenticateAsync(_context, target);
        if (result.Succeeded && _context.Request.Headers[ApiFactory.ProbeHeader].ToString() is { Length: > 0 } probe)
        {
            ApiFactory.AuthenticatedBy[probe] = target;
        }

        return result;
    }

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
        var environmentSession = userId.StartsWith(ApiFactory.EnvironmentSessionMarker, StringComparison.Ordinal);
        if (environmentSession)
        {
            userId = userId[ApiFactory.EnvironmentSessionMarker.Length..];
        }

        var tenant = tenants.GetTenantByApplicationDomain(Request.Host.Host);
        var identity = new ClaimsIdentity(
        [
            new Claim(BlocksContext.USER_ID_CLAIM, userId),
            new Claim(BlocksContext.TENANT_ID_CLAIM, tenant?.TenantId ?? string.Empty),
            .. environmentSession
                ? new[] { new Claim(BlocksContext.IMPERSONATED_CLAIM, "true"), new Claim(BlocksContext.IMPERSONATION_SESSION_ID_CLAIM, "session-1") }
                : [],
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
