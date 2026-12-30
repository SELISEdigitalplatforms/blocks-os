import { tStatic } from "@seliseblocks/genesis-os";

const LOGIC_FUNCTIONS_MODULE = "logic.functions";
/** Presentation helpers shared by the function app pages (times, durations, counts). */

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/**
 * "3 min ago" — the design shows relative times with the absolute one in a tooltip, so this
 * intentionally stays coarse. Falls back to the plain value if the date cannot be parsed.
 */
export const formatRelativeTime = (value?: string | null, now: number = Date.now()): string => {
  if (!value) return "—";
  const timestamp = new Date(value).getTime();
  if (Number.isNaN(timestamp)) return value;

  const elapsed = now - timestamp;
  if (elapsed < 0) return tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.JUST_NOW");
  if (elapsed < MINUTE) return tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.JUST_NOW");
  if (elapsed < HOUR) {
    return tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.MIN_AGO", { value: Math.floor(elapsed / MINUTE) });
  }
  if (elapsed < DAY) {
    // At least one hour here, so the plural forms give "1 hour ago" / "N hours ago" exactly.
    return tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.HOURS_AGO", { count: Math.floor(elapsed / HOUR) });
  }
  const days = Math.floor(elapsed / DAY);
  return days === 1
    ? tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.YESTERDAY")
    : tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.DAYS_AGO", { value: days });
};

/** Absolute timestamp for a tooltip next to a relative one. */
export const formatAbsoluteTime = (value?: string | null): string => {
  if (!value) return "";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString();
};

/** Time of day with milliseconds — log lines and the run's stage timeline. */
export const formatTimeOfDay = (value?: string | null): string => {
  if (!value) return "";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  const time = date.toLocaleTimeString([], { hour12: false });
  return `${time}.${String(date.getMilliseconds()).padStart(3, "0")}`;
};

/**
 * "684 ms", "7.99 s", "2 min 3 s". The two decimals are hundredths of a second, not milliseconds:
 * 7.99 s is 7990 ms.
 *
 * Both handovers carry rather than round in place. Rounding each part on its own printed "60.00 s"
 * at 59_999 ms and "1 min 60 s" at 119_600 ms — the seconds are rounded up to a full minute that
 * the minutes half, floored independently, never hears about.

 */
export const formatDuration = (durationMs?: number | null): string => {
  if (durationMs == null) return "—";
  if (durationMs < 1000) return tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.DURATION_MS", { value: durationMs });

  const seconds = (durationMs / 1000).toFixed(2);
  if (Number(seconds) < 60) return tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.DURATION_S", { value: seconds });

  const totalSeconds = Math.round(durationMs / 1000);
  return tStatic(LOGIC_FUNCTIONS_MODULE, "FORMAT.DURATION_MIN_S", {
    value: Math.floor(totalSeconds / 60),
    value2: totalSeconds % 60,
  });
};

export const formatRunCount = (count?: number | null): string =>
  count == null ? "—" : count.toLocaleString();
