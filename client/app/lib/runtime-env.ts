/// <reference types="vite/client" />
const PLACEHOLDER_PREFIX = "__BLOCKS_";

export type RuntimeKey =
  | "BLOCKS_BASE_DOMAIN"
  | "BLOCKS_X_BLOCKS_KEY"
  | "BLOCKS_GOOGLE_SITE_KEY"
  | "BLOCKS_CONSTRUCT_URL"
  | "BLOCKS_GITHUB_SSO_CLIENT_ID"
  | "BLOCKS_OIDC_CLIENT_ID"
  | "BLOCKS_DEV_HOST"
  | "BLOCKS_IAM_BASE_URL"
  | "BLOCKS_IAM_CALLBACK_URL"
  | "BLOCKS_LOCALIZATION_BASE_URL"
  | "BLOCKS_PUBLIC_API_BASE_URL"
  | "BLOCKS_LOCALIZATION_CALLBACK_URL"
  | "BLOCKS_AGENTS_BASE_URL"
  | "BLOCKS_AGENTS_CALLBACK_URL"
  | "BLOCKS_DATA_BASE_URL"
  | "BLOCKS_DATA_CALLBACK_URL"
  | "BLOCKS_OS_BASE_URL"
  | "BLOCKS_OS_CALLBACK_URL"
  | "BLOCKS_UTILITIES_BASE_URL"
  | "BLOCKS_UTILITIES_CALLBACK_URL"
  | "BLOCKS_LOGIC_BASE_URL"
  | "BLOCKS_LOGIC_CALLBACK_URL"
  | "BLOCKS_MONITOR_BASE_URL"
  | "BLOCKS_MONITOR_CALLBACK_URL"
  | "BLOCKS_RELEASE_BASE_URL"
  | "BLOCKS_RELEASE_CALLBACK_URL"
  | "BLOCKS_STUDIO_BASE_URL"
  | "BLOCKS_STUDIO_CALLBACK_URL"
  | "BLOCKS_DATA_CLIENT_ID"
  | "BLOCKS_IAM_CLIENT_ID"
  | "BLOCKS_LOCALIZATION_CLIENT_ID"
  | "BLOCKS_AGENTS_CLIENT_ID"
  | "BLOCKS_OS_CLIENT_ID"
  | "BLOCKS_UTILITIES_CLIENT_ID"
  | "BLOCKS_LOGIC_CLIENT_ID"
  | "BLOCKS_MONITOR_CLIENT_ID"
  | "BLOCKS_RELEASE_CLIENT_ID"
  | "BLOCKS_STUDIO_CLIENT_ID"
  /** Host of the blocks-functions user API (`/api/fn`); empty = this origin. */
  | "BLOCKS_FUNCTIONS_BASE_URL"
  | "BLOCKS_CNAME_BASE_URL"
  /** Billing's host: the checkout page calls its public checkout API (`/checkout/v1`). */
  | "BLOCKS_BILLING_BASE_URL"
  // data console (modules/data)
  | "BLOCKS_GRAPHQL_PUBLIC_URL"
  | "BLOCKS_GRAPHQL_DEPRECATED_SINCE"
  | "BLOCKS_DATA_IMPORT_SAMPLE_FILE"
  // localization console (modules/localization): "true" shows the AI translation card
  | "BLOCKS_LOCALIZATION_AI_MODEL_SELECTION";

export const isPlaceholder = (value?: string) =>
  !!value && value.startsWith(PLACEHOLDER_PREFIX) && value.endsWith("__");

/**
 * Self-referential keys: the OS SPA is served from the OS API's own `wwwroot`, so its base URL is
 * always the origin the page was loaded from. Deriving it from `window.location` instead of the
 * injected secret is what lets a preview host (e.g. `dev-os-546.blocksdevelopers.com`) call its own
 * backend rather than whatever host the shared environment secret happens to name.
 */
const SELF_ORIGIN_KEYS = new Set<RuntimeKey>(["BLOCKS_OS_BASE_URL"]);

/** Empty unless we are in a browser on a real origin (jsdom/SSR/Node give `undefined` or "null"). */
const selfOrigin = (): string => {
  const origin = globalThis.window?.location?.origin;
  return origin && origin !== "null" ? origin : "";
};

/**
 * @param loadEnvMap When set (e.g. Vite `loadEnv` in `vite.config.ts`), used first so Node-side
 *   tooling matches `.env` / mode files before `window` / `import.meta.env`. This also keeps the
 *   Vite dev-server proxy target reading the configured `.env` value for `SELF_ORIGIN_KEYS`, which
 *   is what it needs -- resolving those against the browser origin would make the proxy target
 *   itself.
 */
export const getRuntimeEnv = (key: RuntimeKey, loadEnvMap?: Record<string, string>): string => {
  if (loadEnvMap) {
    const fromLoadEnv = loadEnvMap[key];
    if (fromLoadEnv && !isPlaceholder(fromLoadEnv)) {
      return fromLoadEnv;
    }
  }

  if (SELF_ORIGIN_KEYS.has(key)) {
    const origin = selfOrigin();
    if (origin) {
      return origin;
    }
  }

  const windowValue = (
    globalThis.window as (Window & { __BLOCKS_ENV__?: Partial<Record<RuntimeKey, string>> }) | undefined
  )?.__BLOCKS_ENV__?.[key];
  if (windowValue && !isPlaceholder(windowValue)) {
    return windowValue;
  }

  const viteEnv = import.meta?.env as Record<string, string | undefined> | null | undefined;
  const fromViteDefine = viteEnv?.[key];

  if (fromViteDefine && !isPlaceholder(fromViteDefine)) {
    return fromViteDefine;
  }

  return "";
};
