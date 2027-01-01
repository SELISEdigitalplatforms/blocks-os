import { useProjectStore } from "@seliseblocks/genesis-os";

/**
 * Billing refusals: OS, IAM and Release ask the Billing service before a billable operation (create an
 * environment, add a member, start a build, ...) and answer HTTP 403 when the project's plan does not
 * allow it. The body is `{ isSuccess: false, errors: { billing: "<message>" }, billing: { ... } }`.
 *
 * genesis-os's HttpClient keeps only `errors` on the thrown `HttpError`, so the console sees the
 * message under `errors.billing` and nothing else. That key is enough to tell a plan refusal apart
 * from any other failure, and to offer the way out: the project's Subscription & usage page, where
 * the plan is changed.
 */

/** The key under `errors` that carries billing's message (the servers' `BillingGuard.ErrorKey`). */
export const BILLING_ERROR_KEY = "billing";

/**
 * The Subscription & usage page without a project: a route that opens the current project's page (or the console when there is
 * none). IAM and Release link here, as they do not know the project's id.
 */
export const SUBSCRIPTION_USAGE_PATH = "/app/project/subscription-usage";

const PROJECT_IN_PATH = /^\/app\/project\/([^/]+)(?:\/|$)/;

/**
 * The id (tenant group) of the project on screen: from the URL, else the project OS has selected, else the user's only project;
 * null when none of them tells (OS keeps only the project list across page loads, not the selection).
 */
export const currentProjectId = (pathname: string = window.location.pathname): string | null => {
  const inPath = PROJECT_IN_PATH.exec(pathname)?.[1];
  if (inPath && inPath !== "subscription-usage") return decodeURIComponent(inPath);
  const { selectedTenantGroup, selectedProject, projects } = useProjectStore.getState();
  const selected = selectedTenantGroup || selectedProject?.tenantGroupId;
  if (selected) return selected;
  const groups = new Set((projects ?? []).map((project) => project.tenantGroupId).filter(Boolean));
  return groups.size === 1 ? [...groups][0] : null;
};

/** A project's Subscription & usage page, where the plan is changed. */
export const subscriptionUsagePathOf = (projectId: string): string =>
  `/app/project/${encodeURIComponent(projectId)}/subscription-usage`;

/** The current project's Subscription & usage page; the project-less route when no project is known. */
export const subscriptionUsagePath = (pathname?: string): string => {
  const projectId = currentProjectId(pathname);
  return projectId ? subscriptionUsagePathOf(projectId) : SUBSCRIPTION_USAGE_PATH;
};

/** True when `errors` (an `HttpError.errors`) is a billing refusal: a non-blank message under `billing`. */
export const isBillingRefusal = (errors: unknown): boolean => {
  if (typeof errors !== "object" || errors === null || Array.isArray(errors)) return false;
  const message = (errors as Record<string, unknown>)[BILLING_ERROR_KEY];
  return typeof message === "string" && message.trim().length > 0;
};

type Navigate = (path: string) => void;

// The toaster renders outside the router, so the app hands in the router's navigate at start-up
// (main.tsx). Until then, and in tests, a plain page load does the job.
const assignLocation: Navigate = (path) => window.location.assign(path);
let navigate: Navigate = assignLocation;

/** Sets how the console moves to another page (the router's navigate); `null` restores a page load. */
export const setBillingUpgradeNavigator = (fn: Navigate | null): void => {
  navigate = fn ?? assignLocation;
};

/** Opens the current project's Subscription & usage page. */
export const openSubscriptionUsage = (): void => navigate(subscriptionUsagePath());
