/** i18n namespace of the Tenant Function App screens (`modules/logic/i18n/logic.function-app.en.json`). */
export const FUNCTION_APP_MODULE = "logic.function-app";

/** Paths under `api.logic` (base `/api/logic`). */
const BASE = "/functionapp";

export const FUNCTION_APP_ENDPOINTS = {
  WORKSPACE: `${BASE}/workspace`,
  WORKSPACE_FILE: `${BASE}/workspace/file`,
  WORKSPACE_DISCARD: `${BASE}/workspace/discard`,
  WORKSPACE_DIFF: `${BASE}/workspace/diff`,
  WORKSPACE_COMMIT: `${BASE}/workspace/commit`,
  WORKSPACE_HISTORY: `${BASE}/workspace/history`,
  WORKSPACE_COMMITS: `${BASE}/workspace/commits`,
  WORKSPACE_RESTORE: `${BASE}/workspace/restore`,
  DEPLOYS: `${BASE}/deploys`,
  ROLLBACK: `${BASE}/rollback`,
  PAUSE: `${BASE}/pause`,
  RESUME: `${BASE}/resume`,
  STATUS: `${BASE}/status`,
  LIVE: `${BASE}/live`,
  LIVE_STREAM: `${BASE}/live/stream`,
  /** Appended to `FUNCTIONS/<id>`: the live log lines of one function (Server-Sent Events). */
  FUNCTION_LOGS_STREAM_SUFFIX: "/logs/stream",
  RUNS: `${BASE}/runs`,
  SETTINGS: `${BASE}/settings`,
  /** Deployed functions with visibility, access rules and routes (workflow function step). */
  FUNCTIONS: `${BASE}/functions`,
  MONITOR_RUNS: `${BASE}/monitor/runs`,
  MONITOR_STATS: `${BASE}/monitor/stats`,
  MONITOR_POD_EVENTS: `${BASE}/monitor/pod-events`,
  MONITOR_AUDIT: `${BASE}/monitor/audit`,
  MONITOR_BUILDS: `${BASE}/monitor/builds`,
  PACKAGES_SEARCH: `${BASE}/packages/search`,
  PACKAGES_VERSIONS: `${BASE}/packages/versions`,
  SCANS_PACKAGES: `${BASE}/scans/packages`,
  SCANS_COMMITS: `${BASE}/scans/commits`,
  PLAYGROUND_SAVED: `${BASE}/playground/saved`,
  PLAYGROUND_ACTION: `${BASE}/playground/action`,
  PLAYGROUND_SCHEDULE: `${BASE}/playground/schedule`,
} as const;

/** Workspace layout (same rules as the server's WorkspacePathRules). */
export const WORKSPACE_PATHS = {
  FUNCTIONS: "functions/",
  MIDDLEWARE: "middleware/",
  LIB: "lib/",
  INIT: "init.ts",
  PACKAGE_JSON: "package.json",
  SETTINGS: ".blocks/",
  FUNCTION_SETTINGS: ".blocks/functions/",
  MIDDLEWARE_SETTINGS: ".blocks/middleware/",
  /** The declared workflow actions (`ctx.send.workflow`): a JSON array, edited as a normal file. */
  ACTIONS: ".blocks/actions.json",
} as const;

export const FUNCTION_ID_PATTERN = /^[a-z0-9][a-z0-9-]{0,62}$/;
export const MIDDLEWARE_NAME_PATTERN = /^[A-Za-z0-9_-]{1,64}$/;
export const LIB_NAME_PATTERN = /^[A-Za-z0-9_-][A-Za-z0-9._-]*(\/[A-Za-z0-9_-][A-Za-z0-9._-]*)*$/;

/**
 * Route segments of the Function App pages under `functions/`. They start with `-`, which a function id never does,
 * so `functions/:functionId` can never shadow them and no function id is taken.
 */
export const FUNCTION_APP_ROUTES = {
  LIST: "functions",
  DETAIL: (id: string) => `functions/${id}`,
  PLAYGROUND: "functions/-/playground",
  DASHBOARD: "functions/-/dashboard",
} as const;

export const FUNCTION_APP_QUERY_KEY = "function-app";

/** Breadcrumb titles of the Function App pages: the `-` route segment is hidden. */
export const FUNCTION_APP_CRUMBS: Record<string, string | null> = { "/app/functions/-": null };

/**
 * ctx.config keys Blocks keeps for itself (server `ReservedConfigKeys`, e.g. the migrated old functions' workflow key):
 * functions read them, but users never see or set them, so the screens never list them.
 */
const RESERVED_CONFIG_PREFIX = "classic.";
export const isReservedConfigName = (name: string) => name.toLowerCase().startsWith(RESERVED_CONFIG_PREFIX);

/** OS pages the screens link to (relative to the environment route). */
export const OS_SECRETS_PATH = "secret-management/secret";
export const OS_ACTIONS_PATH = "secret-management/actions";

/** Short commit id as the screens show it. */
export const shortId = (id: string | null | undefined) => (id ? id.slice(0, 7) : "");

/** Path prefix of a function call on the cluster Gateway (`/api/fn` + `x-blocks-key`). */
export const FUNCTION_CALL_PREFIX = "/api/fn";
