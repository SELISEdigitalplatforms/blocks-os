# DevOps handoff

Ingress and gateway changes are applied by the devops team from this file; no task changes them. One section per area,
added as the area folds into the Api.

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
| Data console calls that belong to os (`/api/Log/*`, `/api/Notification/Save`, captcha, MFA) | `/api/<route>` to `/api/os/<route>` (they are os controllers) |
| Data console SignalR | `/api/logic/notificationHub` once logic folds in; until then the old logic host. `@seliseblocks/genesis-os` 4.5 builds the hub URL itself as `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub` (WebSocket, no negotiation), and the data module only listens to its window events. So with `BLOCKS_LOGIC_BASE_URL` on the new host the ingress must map `/api/NotificationHub` to `/api/logic/notificationHub` (WebSocket upgrade allowed); without that map the legacy os rewrite would send it to `/api/os/NotificationHub` |
| `/ping`, `/health/live`, `/health/ready`, `/swagger*` | served once by the Api at the same paths; no alias needed |

What the Api accepts (so the alias table can be checked against it): every data route at `/api/data/...`; the GraphQL
endpoint at `POST|GET /api/data/gateway`; REST at `/api/data/gateway/{entity}`, `/api/data/gateway/{entity}/{id}`,
`POST /api/data/gateway/{entity}:{verb}`. The path `/api/gateway/...` is **not** served by the Api (the legacy os rewrite
would send it to the os area and answer 404), so the alias must rewrite it.

Text returned to callers keeps the old public path: the `Location` header of a created record and the 404 problem detail say
`/api/gateway/...`, so response bodies do not change. Graph Log stores `PathBase + Path`: history shows
`/api/data/gateway/...` from switch-over on (accepted).

Not covered by an alias, to be inventoried and repointed before switch-over: in-cluster callers that use the data service's
k8s service name.
