# DevOps handoff

Notes for whoever sets up ingress and deployment for blocks-os-net-react.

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
