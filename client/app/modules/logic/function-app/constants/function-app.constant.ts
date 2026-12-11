/** i18n namespace of the Tenant Function App screens (`modules/logic/i18n/logic.function-app.en.json`). */
export const FUNCTION_APP_MODULE = "logic.function-app";

/**
 * Paths under `api.logic` (base `/api/logic`). Deploy, status, live, runs, logs, scans, stats, pod events, the service
 * audit and the deploy history go to the Function BE (`fn-service.client`).
 */
const BASE = "/functionapp";

export const FUNCTION_APP_ENDPOINTS = {
  WORKSPACE: `${BASE}/workspace`,
  WORKSPACE_FILE: `${BASE}/workspace/file`,
  WORKSPACE_DISCARD: `${BASE}/workspace/discard`,
  WORKSPACE_DIFF: `${BASE}/workspace/diff`,
  WORKSPACE_COMMIT: `${BASE}/workspace/commit`,
  WORKSPACE_HISTORY: `${BASE}/workspace/history`,
  WORKSPACE_COMMITS: `${BASE}/workspace/commits`,
  /** Several file changes in one step. */
  WORKSPACE_CHANGES: `${BASE}/workspace/changes`,
  /** OS: the plan it keeps (the Function BE reads it from the OS data). */
  PLAN: `${BASE}/plan`,
  /** OS: the console records what a deploy or rollback that succeeded made live (commit, lockfile). */
  LIVE: `${BASE}/live`,
  SETTINGS: `${BASE}/settings`,
  /** OS: one project config value (`/settings/config/{key}`). */
  SETTINGS_CONFIG: `${BASE}/settings/config`,
  /** OS: set / not set of config names and secrets (never values). */
  CONFIG_STATUS: `${BASE}/config-status`,
  /** Deployed functions with visibility, access rules and routes (workflow function step). */
  FUNCTIONS: `${BASE}/functions`,
  /** OS: its own audit (settings, config, plan, lockfile, live commit); the service's audit comes from the Function BE. */
  MONITOR_AUDIT: `${BASE}/monitor/audit`,
  PACKAGES_SEARCH: `${BASE}/packages/search`,
  PACKAGES_VERSIONS: `${BASE}/packages/versions`,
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

/** Paths of the Function BE user API (`fn-service.client` puts them under `/api/fn/manage`). */
export const FN_SERVICE_PATHS = {
  DEPLOYS: "/deploys",
  DEPLOY: (deployId: string) => `/deploys/${encodeURIComponent(deployId)}`,
  DEPLOY_CANCEL: (deployId: string) => `/deploys/${encodeURIComponent(deployId)}/cancel`,
  DEPLOY_LOCKFILE: (deployId: string) => `/deploys/${encodeURIComponent(deployId)}/lockfile`,
  DEPLOY_EVENTS: (deployId: string) => `/deploys/${encodeURIComponent(deployId)}/events`,
  ROLLBACK: "/rollback",
  PAUSE: "/pause",
  RESUME: "/resume",
  STATUS: "/status",
  LIVE: "/live",
  LIVE_STREAM: "/live/stream",
  RUNS: "/runs",
  RUN: (requestId: string) => `/runs/${encodeURIComponent(requestId)}`,
  RUN_LOGS: (requestId: string) => `/runs/${encodeURIComponent(requestId)}/logs`,
  FUNCTION_LOG_STREAM: (functionId: string) => `/functions/${encodeURIComponent(functionId)}/logs/stream`,
  STATS: "/stats",
  STATS_DAILY: "/stats/daily",
  STATS_SUMMARY: "/stats/summary",
  POD_STATS: "/pod-stats",
  UPTIME: "/uptime",
  POD: (name: string) => `/pods/${encodeURIComponent(name)}`,
  POD_EVENTS: "/pod-events",
  AUDIT: "/audit",
  /** The rules the service builds with, and the SDK types (same for every project). */
  RULES: "/rules",
  SDK_TYPES: "/sdk-types",
  /** The plan and limits that apply to the selected project (read-only). */
  LIMITS: "/limits",
} as const;

/** The one Settings tab of the workbench: its tab target (the pages inside are chosen in `settings-nav-store`). */
export const SETTINGS_TAB_TARGET = "@settings";

export const FUNCTION_APP_QUERY_KEY = "function-app";

/** Every config-status read (settings editor, deploy review): one key, so a config change refreshes every view. */
export const CONFIG_STATUS_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "config-status"];

/** Breadcrumb titles of the Function App pages: the `-` route segment is hidden. */
export const FUNCTION_APP_CRUMBS: Record<string, string | null> = { "/app/functions/-": null };

/** OS pages the screens link to (relative to the environment route). */
export const OS_SECRETS_PATH = "secret-management/secret";
export const OS_ACTIONS_PATH = "secret-management/actions";

/** Short commit id as the screens show it. */
export const shortId = (id: string | null | undefined) => (id ? id.slice(0, 7) : "");

/** Path prefix of a function call on the cluster Gateway (`/api/fn` + `x-blocks-key`). */
export const FUNCTION_CALL_PREFIX = "/api/fn";
