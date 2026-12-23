/** The four banner types, as the server stores and sends them. */
export const PLATFORM_BANNER_TYPES = ["Info", "Warning", "Critical", "Success"] as const;

export type PlatformBannerType = (typeof PLATFORM_BANNER_TYPES)[number];

/** The ui-kit `Banner` colour variant each type uses. */
export type PlatformBannerVariant = "info" | "warning" | "destructive" | "success";

export const PLATFORM_BANNER_VARIANTS: Record<PlatformBannerType, PlatformBannerVariant> = {
  Info: "info",
  Warning: "warning",
  Critical: "destructive",
  Success: "success",
};

/** The optional window a banner's link opens. Its texts are shown exactly as the admin wrote them. */
export interface IPlatformBannerDetails {
  /** Empty: the strip shows the default link text in the user's language. */
  linkText: string;
  title: string;
  /** Markdown. Raw HTML is shown as text; see `PlatformBannerMarkdown`. */
  content: string;
  autoOpen: boolean;
}

/**
 * A banner as users see it: the fields `GET /api/os/PlatformBanners/GetActive` returns, and what the
 * shared strip and details window need. No admin-only field (name, apps, dates, order).
 */
export interface IPlatformBanner {
  id: string;
  version: number;
  type: PlatformBannerType;
  message: string;
  isClosable: boolean;
  /** Hours until a closed banner shows again; empty: it stays closed until its version changes. */
  reopenAfterHours?: number | null;
  details: IPlatformBannerDetails | null;
}
