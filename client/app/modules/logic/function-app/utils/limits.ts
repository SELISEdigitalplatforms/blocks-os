import { formatUiNumber } from "@/lib/ui-locale";
import { SETTINGS_TAB_TARGET } from "@/modules/logic/function-app/constants/function-app.constant";
import { useSettingsNav, type SettingsPage } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { openSettingsTab } from "@/modules/logic/function-app/components/workbench/extensions";
import type { IProjectStorage, StorageLevel } from "@/modules/logic/function-app/types/limits.types";

/** From this share of the quota the storage shows a warning. */
export const STORAGE_WARN_PERCENT = 80;

/** The Settings page "Limits & plan". */
export const LIMITS_PAGE: SettingsPage = { kind: "project", page: "limits" };

/** The query value that opens the Limits page from outside the workbench (`functions?settings=limits`). */
export const LIMITS_QUERY_VALUE = "limits";

/** Error codes of a limit; runs and logs that show one link to the Limits page. */
const LIMIT_CODES = new Set([
  "FN_DB_QUOTA",
  "FN_DB_LIMIT",
  "FN_DB_RATE_LIMIT",
  "FN_DB_TOO_LARGE",
  "FN_TIMEOUT",
  "FN_MIDDLEWARE_TIMEOUT",
  "FN_BODY_TOO_LARGE",
  "FN_IPC_TOO_LARGE",
  "FN_NOTIFY_LIMIT",
  "FN_NOTIFY_INVALID",
]);

/** True when an error code (or a text that names one) is about a project limit. */
export const isLimitError = (codeOrText?: string | null): boolean => {
  if (!codeOrText) return false;
  if (LIMIT_CODES.has(codeOrText)) return true;
  return [...LIMIT_CODES].some((code) => codeOrText.includes(code));
};

/** Share of the quota used, 0 to 100 (above 100 shows as 100); null before the first measurement. */
export const storagePercent = (storage: IProjectStorage): number | null => {
  if (storage.usedMb === null || storage.quotaMb <= 0) return null;
  return Math.min(100, Math.round((storage.usedMb / storage.quotaMb) * 100));
};

export const storageLevel = (storage: IProjectStorage | null | undefined): StorageLevel => {
  const usedMb = storage?.usedMb;
  if (usedMb === null || usedMb === undefined || !storage) return "unknown";
  if (usedMb >= storage.quotaMb) return "over";
  return (usedMb / storage.quotaMb) * 100 >= STORAGE_WARN_PERCENT ? "warn" : "ok";
};

const KB = 1024;
const MB = KB * KB;

/** Bytes as KB or MB (whole numbers when exact): 1048576 -> "1 MB", 262144 -> "256 KB". */
export const formatBytes = (bytes: number): string => {
  if (bytes >= MB) return `${formatUiNumber(Math.round((bytes / MB) * 10) / 10)} MB`;
  if (bytes >= KB) return `${formatUiNumber(Math.round(bytes / KB))} KB`;
  return `${formatUiNumber(bytes)} B`;
};

/** Megabytes as MB, or GB from 1024 MB: 512 -> "512 MB", 2048 -> "2 GB". */
export const formatMegabytes = (mb: number): string => (mb >= KB ? `${formatUiNumber(Math.round((mb / KB) * 10) / 10)} GB` : `${formatUiNumber(mb)} MB`);

/** Opens Settings › Project › Limits & plan in the workbench. */
export const openLimitsPage = () => {
  useSettingsNav.getState().go(LIMITS_PAGE);
  openSettingsTab(SETTINGS_TAB_TARGET);
};
