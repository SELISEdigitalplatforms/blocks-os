export type LauncherArea = "os" | "data" | "logic" | "localization" | "monitor";

export interface LauncherApp {
  key: LauncherArea;
  /** Key in `os.shared` (registered at start, so it resolves on every page); `label` wins when set. */
  labelKey?: string;
  label?: string;
  accent: string;
}

/**
 * The five areas of the merged console. The tiles navigate inside the app, with no IAM call. The external apps
 * (agents, utilities, release, studio) stay in genesis's own switcher in the header; see docs/follow-ups.md.
 */
export const LAUNCHER_APPS: LauncherApp[] = [
  { key: "os", label: "OS", accent: "#059669" },
  { key: "data", labelKey: "APP_LAUNCHER.DATA", accent: "#D97706" },
  { key: "logic", labelKey: "APP_LAUNCHER.LOGIC", accent: "#4F46E5" },
  { key: "localization", labelKey: "APP_LAUNCHER.LOCALIZATION", accent: "#0E7490" },
  { key: "monitor", labelKey: "APP_LAUNCHER.MONITOR", accent: "#0891B2" },
];

/** Each area's home, relative to the environment. Monitor's index redirects to its dashboard. */
const AREA_HOME: Record<LauncherArea, string> = {
  os: "dashboard",
  data: "data-gateway",
  logic: "workflow",
  localization: "services/language",
  monitor: "monitor/dashboard",
};

/** Project list, where an area tile goes when no environment is selected. */
export const PROJECT_LIST_PATH = "/app/console";

export const areaHomeRelative = (area: LauncherArea): string => AREA_HOME[area];

export const areaHomePath = (area: LauncherArea, itemId?: string | null): string =>
  itemId ? `/app/${encodeURIComponent(itemId)}/${AREA_HOME[area]}` : PROJECT_LIST_PATH;
