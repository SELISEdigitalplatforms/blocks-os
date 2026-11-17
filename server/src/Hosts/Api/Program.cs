using Api.Composition;
using Api.Composition.Os;
using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using Identifier.DomainService.Shared;

// blocks-os-net-react Api: the five old Api hosts in one (design §7.3). Areas fold in one at a time; today: os.
const string serviceName = "blocks-os-net-react";

var builder = WebApplication.CreateBuilder(args);
ApplicationConfigurations.ConfigureApiEnv(builder, args);
ApiStartup.EnsureNoSwaggerPathBase(builder.Configuration);

var vaultType = ApplicationConfigurations.ResolveVaultType();
var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(serviceName, vaultType);

// Send side: the Api binds no consumer of its own (the workers do), but declares os's queues as the old os host did.
ApplicationConfigurations.ConfigureServices(builder.Services, IdentifierConstants.GetMessageConfiguration(secret.MessageConnectionString));

// The one secret document (design §7.5); a missing document or a Mongo error fails startup.
builder.Configuration.AddServiceSecretDocument(secret);
var areas = new AreaConfiguration(builder.Configuration);

var services = builder.Services;
services.AddBlocksForwardedHeaders(builder.Configuration);
services.AddHealthChecks();

ApplicationConfigurations.ConfigureApi(services, serviceName);
// /api/<area>/...: runs before Genesis's api/ prefix convention whatever the registration order.
services.AddAreaRouteConvention();

services.AddOsArea(builder.Configuration, areas);
SharedRegistrations.AddShared(services, builder.Configuration);

var wwwroot = Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
Directory.CreateDirectory(wwwroot);
await RuntimeConfigRewriter.RewriteRuntimeConfigAsync(wwwroot, builder.Configuration, ApiStartup.ComputedRuntimeTokens);

var app = builder.Build();

// First: old os URLs (/api/Project/Get) become /api/os/... before anything looks at the path.
app.UseLegacyOsRouteRewrite();
// os paths and the console only, as on the old os host.
app.UseBlocksForwardedHeaders();

// Per-area response headers (design §7.4), and os's console headers outside /api.
app.UseOsArea();
app.UseConsoleSecurityHeaders();

// IAM's host-named access cookie becomes a bearer token for same-origin calls to every area (the console sends no
// Referer). Before Genesis's authentication.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase),
    branch => branch.UseMiddleware<HostAccessCookieBearerMiddleware>());

// The console: shell with the style nonce for "/" and for unanswered GETs outside /api (middleware, so /api/** is
// left to the router: 404 for unknown paths, 405 for a wrong verb).
var indexHtmlTemplate = await SpaShell.ReadTemplateAsync(wwwroot);
if (indexHtmlTemplate is not null)
{
    app.MapSpaFallback(indexHtmlTemplate);
}

app.UseDefaultFiles();
app.UseStaticFiles();

// Routing first, so each area's form limit is on the request before Genesis's tenant validation reads the form.
app.UseRouting();
app.UseAreaFormLimits(Areas.Os, OsArea.FormLimitBytes, null);

ApplicationConfigurations.ConfigureMiddleware(app);

await app.RunAsync();

public partial class Program;
