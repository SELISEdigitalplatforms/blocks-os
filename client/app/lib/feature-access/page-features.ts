/**
 * Which console menu (feature) an environment page belongs to (SPEC37 Appendix A).
 *
 * Paths are relative to `/app/{environment}/` and compared by whole segments; the longest match
 * decides. A page that is not listed is always open. The list of features and operations itself is
 * not here: it comes from the server (`ProjectAccess/Features`); the client only knows where each
 * page sits.
 */
const PAGE_FEATURES: ReadonlyArray<readonly [string, string]> = [
  ["secret-management/secret", "secrets"],
  ["secret-management/my-services", "services"],
  ["secret-management/oidc", "oidc"],
  ["iam/oidc-template", "oidc"],
  ["secret-management/client-credentials", "client-credentials"],
  ["secret-management/identity-providers", "identity-providers"],
  ["secret-management/sso", "identity-providers"],
  ["secret-management/external-idp", "external-idp"],
  ["secret-management/captcha", "captcha"],
  ["secret-management/api-verification", "api-verification"],
  ["secret-management/mfa", "mfa"],
  ["secret-management/email", "email"],
  ["secret-management/notification", "notification"],
  ["secret-management/actions", "actions"],
  ["secret-management/webhooks", "webhooks"],
  ["secret-management/integration", "integrations"],
  ["iam/settings", "iam-settings"],
  ["iam/user", "users"],
  ["iam/users", "users"],
  ["iam/user-detail", "users"],
  ["iam/organization", "organizations"],
  ["iam/organizations", "organizations"],
  ["iam/organization-detail", "organizations"],
  ["iam/role", "roles"],
  ["iam/roles", "roles"],
  ["iam/role-detail", "roles"],
  ["iam/permission", "permissions"],
  ["iam/permissions", "permissions"],
  ["iam/permission-detail", "permissions"],
  ["api-settings", "permissions"],
  ["iam/data-access", "data-access"],
  ["iam/signup-link-configurations", "signup-links"],
  ["iam/signup-link-activity", "signup-links"],
  ["data-gateway", "data-gateway"],
  ["storage", "storage"],
  ["schedule", "schedules"],
  ["workflow", "workflows"],
  ["functions", "functions"],
  ["proxy", "proxies"],
  ["services/language", "language"],
  ["services/configure", "language"],
  ["services/extension-guides", "language"],
  ["services/modules", "modules"],
  ["services/glossary", "glossary"],
  ["email-management", "email-management"],
  ["monitor", "monitor"],
  ["lmt/usage", "traces"],
  ["lmt/tracing", "traces"],
  ["lmt/logs", "logs"],
  ["platform-admin/tenants", "tenants"],
  ["platform-admin/banners", "banners"],
];

/** Addresses that only redirect to the first page of a group. */
export const GROUP_REDIRECTS: ReadonlyArray<string> = [
  "secret-management",
  "iam",
  "lmt",
  "platform-admin",
];

const segments = (path: string) => path.split("/").filter(Boolean);

/** Starts-with by whole segments: `iam/role` matches `iam/role/x`, not `iam/roles`. */
const startsWithSegments = (path: string[], prefix: string[]) =>
  prefix.length <= path.length && prefix.every((segment, index) => path[index] === segment);

/**
 * The feature of a page, by its path relative to the environment (`iam/roles/123`), or `null`
 * for a page that is always open (Overview, AI Credits, profile, and anything not listed).
 */
export const featureForPage = (relativePath: string): string | null => {
  const path = segments(relativePath);
  let best: { length: number; feature: string } | null = null;
  for (const [prefix, feature] of PAGE_FEATURES) {
    const parts = segments(prefix);
    if (startsWithSegments(path, parts) && (!best || parts.length > best.length)) {
      best = { length: parts.length, feature };
    }
  }
  return best?.feature ?? null;
};

/** The part of an address after `/app/{environment}/`, or `null` outside an environment. */
export const environmentRelativePath = (pathname: string, itemId: string): string | null => {
  const prefix = `/app/${itemId}`;
  if (pathname !== prefix && !pathname.startsWith(`${prefix}/`)) return null;
  return pathname
    .slice(prefix.length)
    .split("/")
    .filter((segment) => segment !== "")
    .join("/");
};

/** True when the relative path is exactly one of the group roots that only redirect. */
export const isGroupRedirect = (relativePath: string) => GROUP_REDIRECTS.includes(relativePath);
