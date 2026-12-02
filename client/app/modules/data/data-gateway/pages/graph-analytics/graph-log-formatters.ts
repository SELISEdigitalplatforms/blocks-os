import { parseISO } from "date-fns";
import { formatDateTime as formatDataDateTime } from "@/modules/data/lib/date-time";
import { formatUiDate, relativeTimeFromNow, type UiDateFormat } from "@/lib/ui-locale";

/**
 * One date-time vocabulary for the whole analytics section: "30 Aug 2026, 19:09" everywhere a
 * moment is shown, seconds added only where precision matters (log details), and "30 Aug" for
 * day buckets. Month names avoid the dd/MM vs MM/dd ambiguity of an all-numeric format.
 */
const DATE_TIME_WITH_SECONDS: UiDateFormat = {
  englishPattern: "d MMM yyyy, HH:mm:ss",
  intl: {
    day: "numeric",
    month: "short",
    year: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    hourCycle: "h23",
  },
};
const DAY: UiDateFormat = { englishPattern: "d MMM", intl: { day: "numeric", month: "short" } };
const HOUR: UiDateFormat = {
  englishPattern: "d MMM HH:mm",
  intl: { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit", hourCycle: "h23" },
};
const CALENDAR_DATE: UiDateFormat = {
  englishPattern: "d MMM yyyy",
  intl: { day: "numeric", month: "short", year: "numeric" },
};

const EMPTY = "—";

const toDate = (value: string) => {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
};

/** Trace timestamps are UTC instants; render them in the viewer's timezone. */
export const formatDateTime = (value: string) => formatDataDateTime(value);

/**
 * The formatters below follow the UI language (English keeps its previous patterns). `code` defaults to the
 * current language; a caller that memoizes their output passes the language it depends on.
 */

/** Same instant, to the second — for the log details panel. */
export const formatDateTimeWithSeconds = (value: string, code?: string) => {
  const date = toDate(value);
  return date ? formatUiDate(date, DATE_TIME_WITH_SECONDS, code) : EMPTY;
};

/** "5 minutes ago", "2 days ago" — the quickest way to read a log line. */
export const formatRelativeTime = (value: string, code?: string) => {
  const date = toDate(value);
  return date ? relativeTimeFromNow(date, code, { strict: true }) : EMPTY;
};

/**
 * Chart axis label for a day/week bucket. Buckets are calendar days rather than instants, so the
 * date part is read on its own — converting the UTC instant to local time could shift the label
 * onto the previous day.
 */
export const formatDayLabel = (value: string, code?: string) => {
  const date = parseISO(value.slice(0, 10));
  return Number.isNaN(date.getTime()) ? EMPTY : formatUiDate(date, DAY, code);
};

/**
 * Axis label for a bucket. Hourly buckets are instants, so they convert to the viewer's timezone;
 * day and week buckets are calendar dates and must not (see formatDayLabel).
 */
export const formatBucketLabel = (value: string, granularity: string, code?: string) => {
  if (granularity !== "hourly") return formatDayLabel(value, code);

  const date = toDate(value);
  return date ? formatUiDate(date, HOUR, code) : EMPTY;
};

/** Date-range picker label: "24 Aug 2026". */
export const formatCalendarDate = (date: Date, code?: string) => formatUiDate(date, CALENDAR_DATE, code);

/**
 * Whether a time series should draw a marker per point. A line needs two points to draw anything,
 * so a range where only one bucket saw traffic renders as an empty plot without markers. They are
 * dropped once the series is dense enough for them to read as noise.
 */
export const showSeriesMarkers = (pointCount: number) => pointCount <= 32;

/** Durations are recorded in milliseconds. */
export const formatDuration = (durationMs: number) =>
  durationMs >= 1000 ? `${(durationMs / 1000).toFixed(2)} s` : `${Math.round(durationMs)} ms`;

export const formatSize = (bytes: number) => {
  if (!bytes) return "0 B";
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
};
