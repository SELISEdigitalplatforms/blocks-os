/**
 * What a member may do in one environment, from `GetMyAccess.environmentAccess` (SPEC37 §6.2).
 *
 * Shapes the console only. Every call is checked again by the API (SPEC5, SPEC36, SPEC39), so a
 * hidden menu or button is never the protection.
 */
export const ALL_GRANTS = "*";
export const VIEW_OPERATION = "view";

export interface FeatureAccess {
  /** `loading` until the environment is entered and `GetMyAccess` has answered. */
  status: "loading" | "error" | "ready";
  isOwner: boolean;
  /** The owner's display name, or null when the server does not know it. */
  ownerName: string | null;
  /** The environment type of the open environment (`prod`), or null when unknown. */
  environment: string | null;
  /** `can(feature, operation = "view")` in the open environment. */
  can: (feature: string, operation?: string) => boolean;
  /** Whether a menu shows: the member holds any operation of its feature. */
  holdsAny: (feature: string) => boolean;
  /** Whether the member holds any menu at all in this environment. */
  hasAnyMenu: boolean;
  retry: () => void;
}

/** Owner-like answers: used outside an environment and as the default of the context. */
export const OPEN_ACCESS: FeatureAccess = {
  status: "ready",
  isOwner: true,
  ownerName: null,
  environment: null,
  can: () => true,
  holdsAny: () => true,
  hasAnyMenu: true,
  retry: () => undefined,
};

/** Builds the checks from the grants of the open environment (`undefined`: not a member there). */
export const accessFromGrants = (
  grants: readonly string[] | undefined,
  isOwner: boolean,
): Pick<FeatureAccess, "can" | "holdsAny" | "hasAnyMenu"> => {
  const list = grants ?? [];
  const all = isOwner || list.includes(ALL_GRANTS);
  const held = new Set(list);
  return {
    can: (feature, operation = VIEW_OPERATION) => all || held.has(`${feature}::${operation}`),
    holdsAny: (feature) => all || list.some((grant) => grant.startsWith(`${feature}::`)),
    hasAnyMenu: all || list.length > 0,
  };
};
