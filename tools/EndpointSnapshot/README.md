# EndpointSnapshot

Lists every endpoint the five old Apis (os, data, logic, localization, monitor) serve, so later tasks can assert none is
removed from the merged Api (`api/<area>/<route>`; SES stays `logic/SesEvents/Receive`).

    dotnet run --project tools/EndpointSnapshot -- import server/tests/Api.Tests/Parity/snapshot
    dotnet test tools/EndpointSnapshot.Tests

`import/` was removed in Task 26; to run the tool again, extract the cut-off first
(`git archive 001db596 import | tar -x -C <dir>`) and pass `<dir>/import`.

Output: `<area>.json`, an array of `{ area, method, template, anonymous, source }` (camelCase, sorted by template then
method). `template` is the route as served today, no leading slash, constraints kept verbatim
(`api/gateway/{entity:schemaName}/{itemId}`).

## Where endpoints come from

- Controllers: `import/blocks-<repo>/server/Api/Controllers/**` read with Roslyn syntax (`RouteExtractor`). Logic also reads
  `server/MailBoxSyncService/Controllers/**`, a separate host with plain `AddControllers()`, so no `api/` prefix.
- Everything else is hand-written in `extras/<area>.json` (copied next to the tool, merged into its output): Genesis
  `/ping`, `/health/live`, `/health/ready` (all five Api hosts call `ConfigureMiddleware`), data `api/gateway` GET and POST
  (HotChocolate `MapGraphQL`), logic `api/notificationHub` (GET, long-polling POST and DELETE, `/negotiate` POST) and `csp-report`, monitor `health/databases`, and Genesis Swagger in every area (`GET swagger`, `swagger/index.html`, `swagger/v1/swagger.json`; `UseSwagger`/`UseSwaggerUI` run before auth, so anonymous).
  SPA fallbacks (`MapFallback`) and static files are not API endpoints and are left out.

## Route rules

- Genesis `ApiRoutePrefixConvention` (and each host's `GlobalApiRoutePrefixConvention`, which agree for every controller
  here) makes every class-level `[Route]` `api/<route>`, without doubling a leading `api/`. It only rewrites the class
  selector; action templates are combined with it, and an action template starting with `~/` or `/` is absolute and gets no
  prefix.
- `[controller]` is the class name minus `Controller`; `[action]` is `[ActionName]` or the method name minus `Async`.
- One endpoint per `[Http*]` attribute, and one per verb of `[AcceptVerbs]`. `[NonAction]`, static and non-public methods
  are skipped. Constants used in templates (data's `Collection`, `Record`) are resolved across files.

## Anonymous rule

Genesis treats an endpoint with no `IAuthorizeData` as public (`JwtBearerAuthenticationExtension`), and nothing else in
the hosts requires authentication by default (no fallback policy), so `Anonymous` is what a client experiences at the
framework level:

1. `[AllowAnonymous]` on the action or the class: `true` (it wins over any `[Authorize]`).
2. Else `[Authorize]` or `[ProtectedEndPoint]` on the action or the class: `false`.
3. Else (no authorization attribute at all): `true`.

`[NotifierOptionalToken]` is `IAuthorizeData` only so Genesis reads a token that is optional on those actions; it does not
make them protected. Some `true` endpoints still check credentials themselves (data's REST gateway, the notifier send
actions, function and proxy gateways); that is endpoint logic, not framework authorization.
