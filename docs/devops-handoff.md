# DevOps handoff

Ingress and gateway changes are applied by the devops team from this file; no task changes them. One section per area,
added as the area folds into the Api.

## Legacy os-host paths

The old os console calls several non-os services through the os host with plain `/api/<path>` URLs, for example
localization's `/api/Key/Gets` and `/api/Module/Gets`. On the old deployment, path rules on the os ingress sent those
to the right service. The merged console keeps these URLs unchanged.

The Api now routes old os-host paths to the area that serves them itself
(`LegacyOsRouteRewriteMiddleware`, first in the pipeline, before authentication and tenant validation). For a request
to `/api/<path>` whose first segment is not an area name (`os`, `data`, `logic`, `localization`, `monitor`, any
casing):

1. If an os endpoint matches `/api/os/<path>` for the request's HTTP method, it goes to os.
2. Otherwise, if exactly one other area has an endpoint matching `/api/<area>/<path>` for that method, it goes to
   that area.
3. Otherwise (no area, or more than one other area), it goes to os, so an unknown path returns 404 as before.

Matching uses the Api's registered endpoints and normal routing rules (templates, parameters, constraints, case-insensitive
literals, HTTP method). Nothing is configured by hand: when an area folds into the Api, its paths are picked up
automatically. Paths that already start with an area (`/api/data/...`, `/api/OS/...`) are not changed.

**What this means for ingress:** path rules on the os ingress that sent `/api/<path>` to other services (data, logic,
localization, monitor) are no longer needed for the merged host. Send all of `/api/*` on the os host to the
blocks-os-net-react Api. This covers only the os host; the per-path aliases on the old data, logic, localization and
monitor hosts (design §7.2) are still needed.

What devops must prepare outside this repo for each folded-in area. One section per area; areas add their own.

## Localization

### Keys the merged secret document must carry

The Api and Localization.Worker read only the document `blocks-secret-os-net-react` (collection `KeyValueStores`).
These localization keys are not in any appsettings file and must be copied into it from `blocks-secret-localization`
(top level, or under `Areas:Localization:<key>`; a value under `Areas:Localization` is lifted to the top level for the
worker and seen first by the Api's localization area):

| Key | Used by |
|---|---|
| `Salt` | decrypting `AzureOpenAIEncryptedSecret` (assistant). appsettings holds a fallback under `Areas:Localization:Salt`; a value in the document wins |
| `AzureAIEndpoint` | Azure OpenAI endpoint of the assistant |
| `AzureOpenAIEncryptedSecret` | encrypted Azure OpenAI key |
| `AzureAIEncryptionKey` | key that decrypts `AzureOpenAIEncryptedSecret` |
| `FrontendRuntime.BLOCKS_PUBLIC_API_BASE_URL` | public API base URL the console shows in the extension guides (the merged console rewrites the `__BLOCKS_PUBLIC_API_BASE_URL__` token) |

The vault values `AzureOpenAIEncryptedSecret`, `AzureAIEndpoint`, `AzureAIEncryptionKey`, `ChatGptEncryptedSecret` and
`ChatGptEncryptionKey` (class `LocalizationSecret`) are still read from the Genesis cloud vault at startup, as before.

### Anonymous endpoints external callers use

Map these four paths on the public gateway to the Api (`/api/localization/...`); external callers should move to the new
prefix:

| Old | New |
|---|---|
| `GET /api/Key/GetUilmFile` | `GET /api/localization/Key/GetUilmFile` (ETag, `no-cache`, 304) |
| `GET /api/Key/GetUilmManifest` | `GET /api/localization/Key/GetUilmManifest` |
| `GET /api/Language/Gets` | `GET /api/localization/Language/Gets` |
| `GET /api/Module/Gets` | `GET /api/localization/Module/Gets` |

Response compression (brotli, gzip) is applied under `/api/localization` only.

## data (Task 12)

**What the old data host saw on the wire.** `import/blocks-data/server/Api/appsettings*.json` set no `SwaggerOptions:PathBase`,
and the Api never called `UsePathBase`, so the old data host received `/api/...` itself: the public gateway
`api.domain.com/data/v4/*` already *rewrites* the path (drops `/data/v4`, adds nothing; it is not a path base) before it reaches
the data host. Assumption (to be confirmed against the ingress definitions devops owns): the gateway keeps doing the same
rewrite and only its upstream changes.

| Caller today | After switch-over |
|---|---|
| `api.domain.com/data/v4/gateway...` (GraphQL and REST), `.../files/...`, `.../objects/...`, every other data route | retarget to `os.seliseblocks.com` with the rewrite `/data/v4/<rest>` to `/api/data/<rest>`. `Host` header kept (Genesis matches the tenant by domain) |
| Old data console host / service-to-service URLs on the data host | per-path alias on the old data host: `/api/<route>` to `/api/data/<route>` for every route of `server/tests/Api.Tests/Parity/snapshot/data.json`; WebSocket upgrade allowed. `/api/gateway` to `/api/data/gateway` |
| Calls the data console makes to os (`/api/Log/*`, `/api/Notification/Save`, `/api/Storage/Gets`) | the merged console calls `/api/os/...` itself (`api.os`), so it needs no alias. The OLD data console, still on the old data host, keeps calling `/api/Log/*`: alias `/api/Log/*` and the other os paths of that console to `/api/os/<path>` (or send them to the os host, where the legacy os rewrite resolves them) |
| Data console SignalR | `/api/logic/notificationHub` once logic folds in; until then the old logic host. `@seliseblocks/genesis-os` 4.5 builds the hub URL itself as `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub` (WebSocket, no negotiation), and the data module only listens to its window events. So with `BLOCKS_LOGIC_BASE_URL` on the new host the ingress must map `/api/NotificationHub` to `/api/logic/notificationHub` (WebSocket upgrade allowed); without that map the legacy os rewrite would send it to `/api/os/NotificationHub` |
| `/ping`, `/health/live`, `/health/ready`, `/swagger*` | served once by the Api at the same paths; no alias needed |

What the Api accepts (so the alias table can be checked against it): every data route at `/api/data/...`; the GraphQL
endpoint at `POST|GET /api/data/gateway`; REST at `/api/data/gateway/{entity}`, `/api/data/gateway/{entity}/{id}`,
`POST /api/data/gateway/{entity}:{verb}`. The old path `/api/gateway/...` is also accepted: the Api's legacy rewrite (see above) sends it to the data area, so an alias on
the old data host may simply forward `/api/*` unchanged to the os host; rewriting to `/api/data/*` is equally valid.

Text returned to callers keeps the old public path: the `Location` header of a created record and the 404 problem detail say
`/api/gateway/...`, so response bodies do not change. Graph Log stores `PathBase + Path`: history shows
`/api/data/gateway/...` from switch-over on (accepted).

Not covered by an alias, to be inventoried and repointed before switch-over: in-cluster callers that use the data service's
k8s service name.

### data: request sizes, buffering, hosts, keys (fix round 1)

**Body sizes on the os-host ingress** (the Api enforces them too; the ingress must not cut a request short first):

| Path | Limit |
|---|---|
| `POST /api/data/files/UploadFileToLocalStorage` and `POST /api/data/files/upload-file-to-local-storage` (one action, two routes) | at least 101 MiB (the action's limit is 105,906,176 bytes) |
| `/api/data/gateway/**` (REST) | 10 MiB |
| every other path | 15 MiB (os, data and the rest keep the old 15 MB form limit) |

**Streaming.** `GET /api/data/objects/download-zip` streams a zip built on the fly (anonymous; the ticket is the credential). Response buffering must be off for that path (nginx `proxy_buffering off`, `proxy_request_buffering off` for the uploads) and read/send timeouts long (minutes), or large zips are cut or held in the ingress.

**Hosts per environment.** The console and the Api are on each environment's os host (dev `dev-os.blocksdevelopers.com`, stg `stg-os.blocksdevelopers.com`, prod `os.seliseblocks.com`); the old data hosts (`dev-data.blocksdevelopers.com`, `stg-data.blocksdevelopers.com`, `data.seliseblocks.com`) get the per-path alias above. `FrontendRuntime:BLOCKS_DATA_BASE_URL` is the os host of the environment: the console opens `${BLOCKS_DATA_BASE_URL}/swagger/index.html` from its API-docs buttons, and the Api serves Swagger at `/swagger`, so a `BLOCKS_DATA_BASE_URL` still on the old data host sends users to the old Swagger.

**Carried to Phase 5.** `DownloadFilesControllerUrl` and `NotificationServiceUrl` (`Areas:Data:*` in the Api appsettings, and the Data.Worker's own appsettings) still point at the old logic hosts (`https://<env>-logic.../api/Files/DownloadFile`, `/api/Notifier/SendSecretNotification`). Repoint them to `/api/logic/...` when logic folds in.

**Keys the merged secret document must carry, or the appsettings must default** (all read by data code; a missing one is the code's default):

| Key | Where | Note |
|---|---|---|
| `DataGateway:GraphQL:DeprecatedSince`, `:SunsetDate`, `:MigrationGuideUrl` | secret document or appsettings | when unset, no `Deprecation`/`Sunset`/`Link` headers and an empty `__BLOCKS_GRAPHQL_DEPRECATED_SINCE__` |
| `DataGateway:Rest`, `DataGateway:Rest:EntityViewCache` | secret document or appsettings | REST limits and the entity view cache |
| `DataGateway:MaxPageSize`, `DataGateway:SchemaVersionPollSeconds` | secret document or appsettings | |
| `VerioSystemSettings:ApiKey`, `:BaseUri` | secret document | Data.Worker and the Api |
| `ChatGptEncryptedSecret`, `ChatGptEncryptionKey`, `AiCompletionUrl`, `ChatGptTemperature` | Key Vault / secret document | the regex assistant |
| `FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL`, `:BLOCKS_DATA_IMPORT_SAMPLE_FILE` | secret document | filled into `runtime-config.js` |
| `Csp:ExtraFrameSrc`, `Csp:ExtraMediaSrc` | secret document or appsettings | new; empty by default (frames and media from `blob:` and the host only) |
