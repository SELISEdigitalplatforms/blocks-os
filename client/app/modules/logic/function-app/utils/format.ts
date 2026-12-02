import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/** "in 14 h", "in 2 days": how far ahead a time is. */
export const formatIn = (at: Date, now: number) => {
  const ahead = at.getTime() - now;
  if (ahead < HOUR) return tStatic(FUNCTION_APP_MODULE, "TIME.IN_MIN", { count: Math.max(1, Math.round(ahead / MINUTE)) });
  if (ahead < DAY) return tStatic(FUNCTION_APP_MODULE, "TIME.IN_HOURS", { count: Math.round(ahead / HOUR) });
  return tStatic(FUNCTION_APP_MODULE, "TIME.IN_DAYS", { count: Math.round(ahead / DAY) });
};

/** "Wed 3 Dec 2026, 02:00 UTC". */
export const formatUtc = (at: Date) =>
  `${at.toLocaleDateString("en-GB", { weekday: "short", day: "numeric", month: "short", year: "numeric", timeZone: "UTC" })}, ${String(at.getUTCHours()).padStart(2, "0")}:${String(at.getUTCMinutes()).padStart(2, "0")} UTC`;

/** "12 KB", "1.2 MB". */
export const formatBytes = (bytes: number) => {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
};

/** "1.2k", "26.1M" — compact counts for downloads and requests. */
export const formatCompact = (value: number | null | undefined) =>
  value === null || value === undefined ? "—" : new Intl.NumberFormat("en", { notation: "compact", maximumFractionDigits: 1 }).format(value);
