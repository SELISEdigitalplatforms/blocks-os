import type { QueryClient } from "@tanstack/react-query";

/** The refusal of the member access check (Genesis: `Forbidden: Feature_Access_Denied`). */
export const FEATURE_ACCESS_DENIED = "Feature_Access_Denied";

/** The query key prefix of the caller's own access (`useGetMyAccess`). */
export const MY_ACCESS_KEY = ["identifier", "project-access", "mine"] as const;

/** A query or mutation whose refusal shows a fallback instead of a toast (name look-ups, C12). */
export const SILENT_ACCESS_DENIED = { silentAccessDenied: true } as const;

/**
 * Whether a failed request was refused by the member access check: a `403` of the API, or a
 * GraphQL `FORBIDDEN` error. The refusal text is looked for anywhere in the error, since REST and
 * GraphQL carry it in different places.
 */
export const isFeatureAccessDenied = (error: unknown): boolean => {
  if (error === null || error === undefined) return false;
  if (typeof error === "string") return error.includes(FEATURE_ACCESS_DENIED);
  try {
    return JSON.stringify(error).includes(FEATURE_ACCESS_DENIED);
  } catch {
    return false;
  }
};

const REFRESH_EVERY_MS = 10_000;
let lastRefresh = 0;

/**
 * Refreshes the caller's access once after a refusal, so a menu taken away disappears (C11). At
 * most once every few seconds, so a page that keeps failing cannot start a loop.
 */
export const refreshAccessOnce = (queryClient: QueryClient, now = Date.now()) => {
  if (now - lastRefresh < REFRESH_EVERY_MS) return false;
  lastRefresh = now;
  void queryClient.invalidateQueries({ queryKey: [...MY_ACCESS_KEY] });
  return true;
};

/** For tests: forget the last refresh. */
export const resetAccessRefresh = () => {
  lastRefresh = 0;
};

interface WithMeta {
  meta?: Record<string, unknown>;
}

/**
 * Watches every query and mutation of the app: a refusal of the member access check shows one
 * toast and refreshes the access once. Background name look-ups mark themselves silent.
 */
export const watchAccessDenied = (queryClient: QueryClient, showToast: () => void) => {
  const handle = (error: unknown, owner: WithMeta | undefined) => {
    if (!isFeatureAccessDenied(error)) return;
    if (owner?.meta?.silentAccessDenied === true) return;
    showToast();
    refreshAccessOnce(queryClient);
  };
  const stopQueries = queryClient.getQueryCache().subscribe((event) => {
    if (event.type === "updated" && event.action.type === "error") {
      handle(event.action.error, event.query.options as WithMeta);
    }
  });
  const stopMutations = queryClient.getMutationCache().subscribe((event) => {
    if (event.type === "updated" && event.action.type === "error") {
      handle(event.action.error, event.mutation.options as WithMeta);
    }
  });
  return () => {
    stopQueries();
    stopMutations();
  };
};
