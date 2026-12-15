import type { IPlatformBanner } from "@/components/platform-banner/platform-banner.types";

/**
 * What this browser remembers about the banners, per banner id and version, in `localStorage`:
 * - `platform-banner:closed:{id}`: the version the user closed. A higher version (an admin's edit) shows it again.
 * - `platform-banner:opened:{id}`: the version whose window already opened by itself.
 *
 * Signing in or out keeps both. When storage is blocked or full, the same records are kept in memory, so closing
 * and opening by itself still last for the current page view.
 */
const CLOSED_PREFIX = "platform-banner:closed:";
const OPENED_PREFIX = "platform-banner:opened:";

type BannerVersion = Pick<IPlatformBanner, "id" | "version">;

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
export const openedStorageKey = (id: string) => `${OPENED_PREFIX}${id}`;

/** True when the user closed this banner at its current version. */
export const isBannerClosed = (banner: BannerVersion) =>
  read(closedStorageKey(banner.id)) === String(banner.version);

export const rememberBannerClosed = (banner: BannerVersion) =>
  write(closedStorageKey(banner.id), String(banner.version));

/** True when this banner's window already opened by itself at its current version. */
export const wasBannerAutoOpened = (banner: BannerVersion) =>
  read(openedStorageKey(banner.id)) === String(banner.version);

export const rememberBannerAutoOpened = (banner: BannerVersion) =>
  write(openedStorageKey(banner.id), String(banner.version));

/** Tests only: forget the in-memory records, as a new page view would. */
export const resetPlatformBannerPageView = () => pageView.clear();
