import { formatUiDate } from "@/lib/ui-locale";
import type { PlatformBannerType } from "@seliseblocks/genesis-os/components";
import type { PlatformBannerStatus } from "@/pages/platform-admin/platform-admin.service";

export const BANNER_STATUSES: PlatformBannerStatus[] = ["Live", "Scheduled", "Ended", "Off"];

export const STATUS_LABELS: Record<PlatformBannerStatus, string> = {
  Live: "PLATFORM_ADMIN.BANNER_STATUS_LIVE",
  Scheduled: "PLATFORM_ADMIN.BANNER_STATUS_SCHEDULED",
  Ended: "PLATFORM_ADMIN.BANNER_STATUS_ENDED",
  Off: "PLATFORM_ADMIN.BANNER_STATUS_OFF",
};

export const TYPE_LABELS: Record<PlatformBannerType, string> = {
  Info: "PLATFORM_ADMIN.BANNER_TYPE_INFO",
  Warning: "PLATFORM_ADMIN.BANNER_TYPE_WARNING",
  Critical: "PLATFORM_ADMIN.BANNER_TYPE_CRITICAL",
  Success: "PLATFORM_ADMIN.BANNER_TYPE_SUCCESS",
};

/** The HTTP status of a failed request (`HttpError.status`), or null when it never got an answer. */
export const httpStatusOf = (error: unknown): number | null => {
  const status = (error as { status?: unknown } | null)?.status;
  return typeof status === "number" ? status : null;
};

/** The ui-kit `Banner` colours of each type, for the list's badge. The banner itself comes from genesis-os. */
export const PLATFORM_BANNER_VARIANTS: Record<
  PlatformBannerType,
  "info" | "warning" | "destructive" | "success"
> = {
  Info: "info",
  Warning: "warning",
  Critical: "destructive",
  Success: "success",
};

/** Limits, the same as the server's (§6.2). Lengths are UTF-16 lengths, as on the server. */
export const BANNER_LIMITS = {
  name: 80,
  message: 280,
  linkText: 24,
  title: 100,
  content: 5000,
  /** Hours until a closed banner shows again (30 days). */
  reopenAfterHours: 720,
  /** Live banners each app shows at once. */
  shownPerApp: 3,
} as const;

/** Status from on/off and the dates, as the server computes it: Off, then Ended, then Scheduled, else Live. */
export const bannerStatusAt = (
  banner: { isEnabled: boolean; startsAt?: string | null; endsAt?: string | null },
  now: Date,
): PlatformBannerStatus => {
  if (!banner.isEnabled) return "Off";
  if (banner.endsAt && new Date(banner.endsAt).getTime() <= now.getTime()) return "Ended";
  if (banner.startsAt && new Date(banner.startsAt).getTime() > now.getTime()) return "Scheduled";
  return "Live";
};

/** The status badge's variant and classes (§4 Tokens). */
export const STATUS_BADGES: Record<
  PlatformBannerStatus,
  { variant: "success" | "info" | "outline"; className?: string }
> = {
  Live: { variant: "success" },
  Scheduled: { variant: "info" },
  Ended: { variant: "outline", className: "bg-muted text-muted-foreground" },
  Off: { variant: "outline" },
};

/** "10 Dec 2026, 09:00" in the browser's time zone. */
export const formatBannerDate = (iso: string): string =>
  formatUiDate(new Date(iso), {
    englishPattern: "d MMM yyyy, HH:mm",
    intl: { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" },
  });

const pad = (value: number) => String(value).padStart(2, "0");

/** A `datetime-local` value ("2027-01-10T09:00") for an instant, in the browser's time zone. */
export const toLocalInputValue = (value: Date | string): string => {
  const date = typeof value === "string" ? new Date(value) : value;
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
};

const LOCAL_INPUT = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/;

/** The instant a `datetime-local` value means in the browser's time zone, or null when it is not a full date-time. */
export const parseLocalInputValue = (value: string): Date | null => {
  const match = LOCAL_INPUT.exec(value);
  if (!match) return null;
  const [, year, month, day, hour, minute] = match.map(Number);
  const date = new Date(year, month - 1, day, hour, minute, 0, 0);
  return Number.isNaN(date.getTime()) ? null : date;
};

/** UTC ISO 8601 with seconds 0 ("2027-01-10T03:00:00Z"), as the API takes `startsAt` and `endsAt`. */
export const toUtcIso = (date: Date): string => date.toISOString().replace(/\.\d{3}Z$/, "Z");
