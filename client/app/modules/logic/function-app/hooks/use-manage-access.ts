import { useQuery } from "@tanstack/react-query";
import { userService } from "@blocks-idp/iam/services/user.service";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { lookupPermissionRoles } from "@/modules/logic/function-app/services/function-permission.service";

/** The right the Function BE asks for on every change (Events and Inbox actions, deploy, settings). */
export const MANAGE_RESOURCE = "blocks-logic::function::manage";

const ACCESS_STALE_MS = 5 * 60_000;

type Grants = Readonly<Record<string, readonly string[]>> | readonly string[];

const flatten = (grants: Grants | undefined): string[] => {
  if (!grants) return [];
  return Array.isArray(grants) ? [...grants] : Object.values(grants as Record<string, string[]>).flat();
};

/**
 * Whether the signed-in user has the manage right: `true` / `false` only when IAM shows both the user's roles and the
 * permission's roles; `null` when it cannot be told (then the buttons stay and the server's 403 still decides).
 */
export const manageAccessOf = (user: { roles?: Grants; permissions?: Grants } | undefined, permissionRoles: readonly string[] | null | undefined): boolean | null => {
  if (!user) return null;
  if (flatten(user.permissions).includes(MANAGE_RESOURCE)) return true;
  const mine = flatten(user.roles);
  if (!permissionRoles || mine.length === 0) return null;
  return mine.some((role) => permissionRoles.includes(role));
};

/**
 * Can the user change things (Resume, Retry, Run again, Delete)? Only a known "no" returns false, so a user IAM does
 * not let us read (or a slow answer) still gets the buttons and the server's 403 stays the last word.
 */
export const useManageAccess = () => {
  const me = useQuery({
    queryKey: [FUNCTION_APP_QUERY_KEY, "manage-access", "me"],
    queryFn: async () => (await userService.me()).data,
    staleTime: ACCESS_STALE_MS,
    retry: false,
  });
  const roles = useQuery({
    queryKey: [FUNCTION_APP_QUERY_KEY, "manage-access", "permission"],
    queryFn: () => lookupPermissionRoles(MANAGE_RESOURCE),
    staleTime: ACCESS_STALE_MS,
    retry: false,
  });
  const known = manageAccessOf(me.data, roles.data);
  return { canManage: known !== false };
};
