/**
 * The apps a banner can target: the genesis-react `ServiceName` each app passes to `BlocksAppLayout`, plus
 * `blocks-os`. The server holds the same list (`PlatformBannerApps`); adding an app is a change on both sides.
 * `labelKey` is a key of the `os.platform-admin` module, the only screen that names the apps.
 */
export const PLATFORM_BANNER_APPS = [
  { id: "blocks-os", labelKey: "PLATFORM_ADMIN.BANNER_APP_BLOCKS_OS" },
  { id: "blocks-iam", labelKey: "PLATFORM_ADMIN.BANNER_APP_IAM" },
  { id: "blocks-agents", labelKey: "PLATFORM_ADMIN.BANNER_APP_AGENTS" },
  { id: "blocks-release", labelKey: "PLATFORM_ADMIN.BANNER_APP_RELEASE" },
  { id: "blocks-utilities", labelKey: "PLATFORM_ADMIN.BANNER_APP_UTILITIES" },
  { id: "blocks-studio", labelKey: "PLATFORM_ADMIN.BANNER_APP_STUDIO" },
] as const;

export type PlatformBannerAppId = (typeof PLATFORM_BANNER_APPS)[number]["id"];
