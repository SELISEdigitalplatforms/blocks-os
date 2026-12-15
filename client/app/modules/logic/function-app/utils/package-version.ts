import type { INpmPackageVersions } from "@/modules/logic/function-app/types/function-app.types";

/**
 * The version "Add" installs: the registry's `latest` tag, else the last listed version, else null (nothing to
 * install). Pre-release and unparsed versions are taken as the registry lists them.
 */
export const pickLatestVersion = (info: Pick<INpmPackageVersions, "latest" | "versions">): string | null => {
  const version = info.latest ?? info.versions.at(-1);
  return version || null;
};
