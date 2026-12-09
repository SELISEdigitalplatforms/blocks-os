import type { IDomain, IEnvRepository } from "@/models/project.model";

/** The host to show for a stored domain: the value without its protocol and trailing slashes. */
export const displayHost = (value: string) => {
  const host = value.trim().replace(/^https?:\/\//i, "");
  let end = host.length;
  while (end > 0 && host[end - 1] === "/") end--;
  return host.slice(0, end);
};

/**
 * A stored domain reduced to its host, for comparing. Stored values differ by protocol, case or a
 * trailing slash ("https://App.example.com/" and "app.example.com" are the same domain).
 */
export const normalize = (value: string) => displayHost(value).toLowerCase();

/** Drops later entries whose host repeats an earlier one, keeping the order. */
const uniqueByHost = (values: string[]) => {
  const seen = new Set<string>();
  return values.filter((value) => {
    const host = normalize(value);
    if (!host || seen.has(host)) return false;
    seen.add(host);
    return true;
  });
};

/**
 * A repository's custom domains, primary first: the list when it has entries, otherwise the single
 * value of a repository saved before the list existed (C16), otherwise none.
 */
export const repoCustomDomains = (repo: IEnvRepository | null | undefined): string[] => {
  if (!repo) return [];
  const list = (repo.customDeploymentUrls ?? []).filter((value) => !!value?.trim());
  if (list.length > 0) return uniqueByHost(list);
  return repo.customDeploymentUrl?.trim() ? [repo.customDeploymentUrl] : [];
};

/**
 * The rows the Custom domains dialog offers (H4, C1, C2): the repository's current domains in their
 * stored order, even when they are no longer verified, so they can be removed; then every verified
 * domain of the project that is not a platform subdomain, in Applications order. One row per host.
 */
export const customDomainOptions = (current: string[], applications: IDomain[]): string[] =>
  uniqueByHost([
    ...current,
    ...applications
      .filter((app) => app.isDomainVerified && app.domainType !== "PlatformSubdomain")
      .map((app) => app.domain),
  ]);

/** The dashboard sections the dialogs link to (ids set in domain-section.tsx and repo-list.tsx). */
export type DashboardSection = "domains" | "repositories";

/** Scrolls a dashboard section into view. */
export const scrollToDashboardSection = (section: DashboardSection) => {
  document.getElementById(section)?.scrollIntoView({ behavior: "smooth", block: "start" });
};
