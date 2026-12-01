import { useCallback } from "react";
import { useLocation } from "react-router";

/**
 * Prefix-based route matching for nav links.
 *
 * Deliberately `startsWith`, not React Router's `NavLink` matching. The menu paths
 * are singular on purpose (`/app/iam/user`, not `/app/iam/users`) so that a detail
 * route like `/app/iam/user-detail/:id` keeps its list entry highlighted. `NavLink`
 * matches on segment boundaries, which would break every one of those.
 */
export function useIsActiveMenu(path: string) {
  const { pathname } = useLocation();

  const checkIsActivePath = useCallback(
    (candidatePath: string) => pathname.startsWith(candidatePath),
    [pathname],
  );

  return { isActivePath: checkIsActivePath(path), checkIsActivePath };
}
