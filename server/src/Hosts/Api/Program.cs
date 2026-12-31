using Api.Composition;
using Api.Composition.Discovery;
using Api.Composition.Os;
using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using Localization.DomainService.Shared.Utilities;

// blocks-os-net-react Api: the five old Api hosts in one (design §7.3): os, localization, data, monitor and logic.
const string serviceName = "blocks-os-net-react";

var builder = WebApplication.CreateBuilder(args);
ApplicationConfigurations.ConfigureApiEnv(builder, args);
ApiStartup.EnsureNoSwaggerPathBase(builder.Configuration);

var vaultType = ApplicationConfigurations.ResolveVaultType();
var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(serviceName, vaultType);

// Send side: the Api binds no consumer of its own (the workers do), but declares its areas' queues as the old hosts did.
ApplicationConfigurations.ConfigureServices(builder.Services, ApiMessaging.Configuration(secret.MessageConnectionString));

// The one secret document (design §7.5); a missing document or a Mongo error fails startup.
builder.Configuration.AddServiceSecretDocument(secret);
// Root tenant guard mode from the secret document or appsettings; a pod environment variable still wins.
RootTenantGuardModeSetting.Apply(builder.Configuration);
// Member access check mode (Off unless set) from the same places; a pod environment variable still wins.
MemberAccessModeSetting.Apply(builder.Configuration);
var areas = new AreaConfiguration(builder.Configuration);

var services = builder.Services;
services.AddBlocksForwardedHeaders(builder.Configuration);
services.AddHealthChecks();

ApplicationConfigurations.ConfigureApi(services, serviceName);
// Swagger: one document per area next to Genesis's v1 (all areas), area tags, unique operation ids (design §7.1).
services.AddAreaSwaggerDocuments(builder.Configuration);
// /api/<area>/...: runs before Genesis's api/ prefix convention whatever the registration order.
services.AddAreaRouteConvention();
// Old os-host paths (/api/Key/Gets) go to the area whose endpoint serves them; see UseLegacyOsRouteRewrite below.
services.AddLegacyOsRouteRewrite();

services.AddOsArea(builder.Configuration, areas);
// localization's AI credentials come from the vault, read once here and passed in (no lazy load at first use).
var localizationSecret = await LocalizationArea.LoadSecretAsync(vaultType);
services.AddLocalizationArea(builder.Configuration, areas, localizationSecret);
await services.AddDataAreaAsync(areas, vaultType);
services.AddMonitorArea(builder.Configuration, areas);
services.AddLogicArea(builder.Configuration, areas);
SharedRegistrations.AddShared(services, builder.Configuration, vaultType);
// Captcha and MFA per named API (API Verification); ConfigureMiddleware adds the check after member access.
services.AddApiVerificationCheck();

// The console's web root (the published client; tests point it at a temp folder). None created here: without one the
// Api serves no console.
var wwwroot = builder.Environment.WebRootPath;
var hasConsole = !string.IsNullOrEmpty(wwwroot) && Directory.Exists(wwwroot);
if (hasConsole)
{
    await RuntimeConfigRewriter.RewriteRuntimeConfigAsync(wwwroot!, builder.Configuration, ApiStartup.ComputedRuntimeTokens);
}

var app = builder.Build();

// Billing's start-up (MongoDB ping, workspaces), once, before the host serves; a failure is logged, not fatal.
await SharedRegistrations.Billing.StartAsync(app.Services).ConfigureAwait(false);

// First: old os-host URLs (/api/Project/Get) become /api/<area>/... (os unless another area alone serves the path)
// before anything looks at the path, including authentication and Genesis's tenant validation.
app.UseLegacyOsRouteRewrite();
// os paths and the console only, as on the old os host.
app.UseBlocksForwardedHeaders();

// Per-area response headers (design §7.4), and os's console headers outside /api.
app.UseOsArea();
app.UseLocalizationArea();
app.UseDataArea();
app.UseMonitorArea();
app.UseLogicArea();
app.UseConsoleSecurityHeaders();

// /.well-known/blocks.json, the public instance discovery document: a short-circuit endpoint, so it runs at UseRouting,
// before Genesis's middleware, wherever it is registered.
app.MapInstanceDiscovery();

// IAM's host-named access cookie becomes a bearer token for same-origin calls to every area (the console sends no
// Referer). Before Genesis's authentication.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase),
    branch => branch.UseMiddleware<HostAccessCookieBearerMiddleware>());

// The console: shell with the style nonce for "/" and for unanswered GETs outside /api (middleware, so /api/** is
// left to the router: 404 for unknown paths, 405 for a wrong verb).
var indexHtmlTemplate = hasConsole ? await SpaShell.ReadTemplateAsync(wwwroot) : null;
if (indexHtmlTemplate is not null)
{
    app.MapSpaFallback(indexHtmlTemplate);
}

app.UseDefaultFiles();
app.UseStaticFiles();

// Routing first, so each area's form limit is on the request before Genesis's tenant validation reads the form.
app.UseRouting();
app.UseAreaFormLimits(Areas.Os, OsArea.FormLimitBytes, null);
app.UseAreaFormLimits(Areas.Localization, LocalizationArea.FormLimitBytes, null);
app.UseAreaFormLimits(Areas.Data, DataArea.FormLimitBytes, null);
app.UseAreaFormLimits(Areas.Monitor, MonitorArea.FormLimitBytes, null);
app.UseAreaFormLimits(Areas.Logic, LogicArea.FormLimitBytes, LogicArea.FormValueLimitBytes);

// Tenant validation also covers logic's notification hub (as the old logic host's prefix did).
ApplicationConfigurations.ConfigureMiddleware(app, tenantValidationPrefixes: [LogicArea.NotificationHubPath.TrimStart('/')]);

// GraphQL after ConfigureMiddleware, so authentication has run and the token is available (tenant from the token, else x-blocks-key).
app.MapDataGraphQL();
// logic's SignalR hub, after ConfigureMiddleware as on the old logic host.
app.MapLogicNotificationHub();

await app.RunAsync();

public partial class Program;
