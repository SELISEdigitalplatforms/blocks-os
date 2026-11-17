import type { RuntimeKey } from "@/lib/runtime-env";

export type LauncherArea = "os" | "data" | "logic" | "localization" | "monitor";

/** i18n keys live in `data.shared` (the old data console's launcher texts). */
type Texts = { label?: string; labelKey?: string; descriptionKey: string };

export type LauncherApp =
  | ({ kind: "area"; key: LauncherArea; accent: string } & Texts)
  | ({
      kind: "external";
      key: string;
      accent: string;
      clientIdKey: RuntimeKey;
      callbackKey: RuntimeKey;
      /** The client id the apps have always used; the runtime config may override it. */
      fallbackClientId: string;
    } & Texts);

/** Each area's home, relative to the environment. */
const AREA_HOME: Record<LauncherArea, string> = {
  os: "dashboard",
  data: "data-gateway",
  logic: "workflow",
  localization: "services/language",
  monitor: "monitor/monitor",
};

/** Project list, where an area tile goes when no environment is selected. */
export const PROJECT_LIST_PATH = "/app/console";

export const areaHomePath = (area: LauncherArea, itemId?: string | null): string =>
  itemId ? `/app/${encodeURIComponent(itemId)}/${AREA_HOME[area]}` : PROJECT_LIST_PATH;

// Same order and client ids as the old data console's launcher. The five areas are one app now: their tiles
// navigate in the app, so no client id is needed for them.
export const LAUNCHER_APPS: LauncherApp[] = [
  {
    kind: "external",
    key: "iam",
    label: "IAM",
    descriptionKey: "BLOCKS_APP_LAUNCHER.IDENTITY_ACCESS",
    accent: "#1A3C8F",
    clientIdKey: "BLOCKS_IAM_CLIENT_ID",
    callbackKey: "BLOCKS_IAM_CALLBACK_URL",
    fallbackClientId: "a5831e15-e193-4a4f-8e10-d04a4ad1705b",
  },
  {
    kind: "area",
    key: "localization",
    labelKey: "BLOCKS_APP_LAUNCHER.LOCALIZATION",
    descriptionKey: "BLOCKS_APP_LAUNCHER.LOCALIZATION",
    accent: "#0E7490",
  },
  {
    kind: "external",
    key: "agents",
    labelKey: "BLOCKS_APP_LAUNCHER.AGENTS",
    descriptionKey: "BLOCKS_APP_LAUNCHER.AI_PLATFORM",
    accent: "#7C3AED",
    clientIdKey: "BLOCKS_AGENTS_CLIENT_ID",
    callbackKey: "BLOCKS_AGENTS_CALLBACK_URL",
    fallbackClientId: "c1565dbc-de65-4966-a427-0ed9e542c678",
  },
  {
    kind: "area",
    key: "data",
    labelKey: "BLOCKS_APP_LAUNCHER.DATA",
    descriptionKey: "BLOCKS_APP_LAUNCHER.DATA_INTEGRATION",
    accent: "#D97706",
  },
  {
    kind: "area",
    key: "os",
    label: "OS",
    descriptionKey: "BLOCKS_APP_LAUNCHER.OPERATING_SYSTEM",
    accent: "#059669",
  },
  {
    kind: "external",
    key: "utilities",
    labelKey: "BLOCKS_APP_LAUNCHER.UTILITIES",
    descriptionKey: "BLOCKS_APP_LAUNCHER.UTILITY_TOOLS",
    accent: "#64748B",
    clientIdKey: "BLOCKS_UTILITIES_CLIENT_ID",
    callbackKey: "BLOCKS_UTILITIES_CALLBACK_URL",
    fallbackClientId: "4f7ae2b9-4b42-4770-9138-63db08538629",
  },
  {
    kind: "area",
    key: "logic",
    labelKey: "BLOCKS_APP_LAUNCHER.LOGIC",
    descriptionKey: "BLOCKS_APP_LAUNCHER.BUSINESS_LOGIC",
    accent: "#4F46E5",
  },
  {
    kind: "area",
    key: "monitor",
    labelKey: "BLOCKS_APP_LAUNCHER.MONITOR",
    descriptionKey: "BLOCKS_APP_LAUNCHER.MONITORING_LOGS",
    accent: "#0891B2",
  },
  {
    kind: "external",
    key: "release",
    labelKey: "BLOCKS_APP_LAUNCHER.RELEASE",
    descriptionKey: "BLOCKS_APP_LAUNCHER.CI_CD_RELEASES",
    accent: "#DC2626",
    clientIdKey: "BLOCKS_RELEASE_CLIENT_ID",
    callbackKey: "BLOCKS_RELEASE_CALLBACK_URL",
    fallbackClientId: "6523b311-256f-4b9a-a88a-2ac4e02bad25",
  },
];

/** IAM's initiate URL for one app: its own client id and callback, as the old launcher built it. */
export const buildInitiateUrl = (
  iamBaseUrl: string,
  blocksKey: string,
  clientId: string,
  redirectUri: string,
): string => {
  const params = new URLSearchParams({ "x-blocks-key": blocksKey, clientId, redirectUri });
  return `${iamBaseUrl.replace(/\/+$/, "")}/api/idp/initiate?${params.toString()}`;
};

/** Only http(s) targets are followed; anything else IAM returns is refused. */
export const isFollowableUrl = (value: unknown): value is string => {
  if (typeof value !== "string") return false;
  try {
    const { protocol } = new URL(value);
    return protocol === "https:" || protocol === "http:";
  } catch {
    return false;
  }
};
