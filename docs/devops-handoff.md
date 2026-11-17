# Devops handoff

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

Map these four paths on the public gateway to the Api (`/api/localization/...`); old URLs without `/localization` keep
working through the Api's legacy rewrite only for the console, so external callers should move to the new prefix:

| Old | New |
|---|---|
| `GET /api/Key/GetUilmFile` | `GET /api/localization/Key/GetUilmFile` (ETag, `no-cache`, 304) |
| `GET /api/Key/GetUilmManifest` | `GET /api/localization/Key/GetUilmManifest` |
| `GET /api/Language/Gets` | `GET /api/localization/Language/Gets` |
| `GET /api/Module/Gets` | `GET /api/localization/Module/Gets` |

Response compression (brotli, gzip) is applied under `/api/localization` only.
