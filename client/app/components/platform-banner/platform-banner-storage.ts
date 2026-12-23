import type { IPlatformBanner } from "@/components/platform-banner/platform-banner.types";

/**
 * What this browser remembers about the banners, per banner id and version, in `localStorage`:
 * - `platform-banner:closed:{id}`: the version the user closed. A higher version (an admin's edit) shows it again.
 * - `platform-banner:closed-at:{id}`: when they closed it (ms). With `reopenAfterHours`, it shows again once those
 *   hours have passed. A record of its own, so `closed` stays the plain version that other readers expect.
 * - `platform-banner:opened:{id}`: the version whose window already opened by itself.
 *
 * Signing in or out keeps both. When storage is blocked or full, the same records are kept in memory, so closing
 * and opening by itself still last for the current page view.
 */
const CLOSED_PREFIX = "platform-banner:closed:";
const CLOSED_AT_PREFIX = "platform-banner:closed-at:";
const OPENED_PREFIX = "platform-banner:opened:";

type BannerVersion = Pick<IPlatformBanner, "id" | "version">;
type ClosedBanner = BannerVersion & Pick<IPlatformBanner, "reopenAfterHours">;

const HOUR_MS = 60 * 60 * 1000;

const pageView = new Map<string, string>();

const read = (key: string): string | null => {
  const remembered = pageView.get(key);
  if (remembered !== undefined) return remembered;
  try {
    return globalThis.localStorage?.getItem(key) ?? null;
  } catch {
    return null;
  }
};

const write = (key: string, value: string) => {
  pageView.set(key, value);
  try {
    globalThis.localStorage?.setItem(key, value);
  } catch {
    // Blocked or full: the in-memory record covers the rest of this page view.
  }
};

export const closedStorageKey = (id: string) => `${CLOSED_PREFIX}${id}`;
export const closedAtStorageKey = (id: string) => `${CLOSED_AT_PREFIX}${id}`;
export const openedStorageKey = (id: string) => `${OPENED_PREFIX}${id}`;

/**
 * How long this banner stays closed: 0 when it shows, Infinity when it waits for a new version. A close without a
 * usable time (none stored, or one in the future because the clock moved) counts as over.
 */
export const msUntilBannerReopens = (banner: ClosedBanner): number => {
  if (read(closedStorageKey(banner.id)) !== String(banner.version)) return 0;
  if (!banner.reopenAfterHours) return Number.POSITIVE_INFINITY;
  const closedAt = Number(read(closedAtStorageKey(banner.id)));
  const now = Date.now();
  if (!closedAt || closedAt > now) return 0;
  return Math.max(0, closedAt + banner.reopenAfterHours * HOUR_MS - now);
};

/** True when the user closed this banner at its current version and its reopen time has not come. */
export const isBannerClosed = (banner: ClosedBanner) => msUntilBannerReopens(banner) > 0;

export const rememberBannerClosed = (banner: BannerVersion) => {
  write(closedAtStorageKey(banner.id), String(Date.now()));
  write(closedStorageKey(banner.id), String(banner.version));
};

/** True when this banner's window already opened by itself at its current version. */
export const wasBannerAutoOpened = (banner: BannerVersion) =>
  read(openedStorageKey(banner.id)) === String(banner.version);

export const rememberBannerAutoOpened = (banner: BannerVersion) =>
  write(openedStorageKey(banner.id), String(banner.version));

/** Tests only: forget the in-memory records, as a new page view would. */
export const resetPlatformBannerPageView = () => pageView.clear();
