import { projectAccessService } from "@blocks-identifier/services/project-access.service";
import {
  IAccessHistoryQuery,
  IMenuGrant,
  ISaveAccessPolicyPayload,
  ISaveProjectAccessPayload,
  VIEW_ACTION,
} from "@blocks-identifier/models/project-access.model";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo } from "react";

const ACCESS_KEY = ["identifier", "project-access"] as const;

/** Everything about project access: the caller's own access, the feature list, the history. */
export const PROJECT_ACCESS_KEY = ACCESS_KEY;
/** The project's access history (SPEC38); refreshed by every People action that writes an entry. */
export const PROJECT_ACCESS_HISTORY_KEY = [...ACCESS_KEY, "history"] as const;

/**
 * The caller's own grants for a project group.
 *
 * Kept separate from `useGetPeople`: the environments page used to call People/Gets purely to
 * read its `isOwner` flag, which now needs the `people::view` grant — so a contributor granted
 * only `environments::*` would have been bounced off a page that has nothing to do with People.
 */
export const useGetMyAccess = (projectGroupId?: string) => {
  return useQuery({
    queryKey: [...ACCESS_KEY, "mine", projectGroupId],
    queryFn: () => projectAccessService.getMyAccess(projectGroupId as string),
    enabled: Boolean(projectGroupId),
    // Grants change rarely and this gates the whole subtree, so it is read on nearly every
    // page. Holding it briefly avoids a refetch on each navigation within the project.
    staleTime: 60 * 1000,
  });
};

/**
 * Convenience view over {@link useGetMyAccess}: `can("people", "invite")`, plus the menu ids the
 * sidebar should keep.
 */
export const useProjectPermissions = (projectGroupId?: string) => {
  const { data, isLoading, isError } = useGetMyAccess(projectGroupId);

  return useMemo(() => {
    const menus: IMenuGrant[] = data?.menus ?? [];
    const isOwner = data?.isOwner ?? false;
    const granted = new Set(
      menus.flatMap((menu) => menu.actions.map((action) => `${menu.menuId}::${action}`)),
    );

    return {
      isLoading,
      isError,
      isOwner,
      role: data?.role ?? "contributor",
      environments: data?.environments ?? [],
      menuIds: menus.map((menu) => menu.menuId),
      /** For an owner this is the whole catalog, so it doubles as "everything grantable". */
      menus,
      /** Any granted menu, or ownership, is enough to open the project shell. */
      hasAnyAccess: isOwner || menus.length > 0,
      /** Owners hold everything implicitly, so they short-circuit every check. */
      can: (menuId: string, action: string = VIEW_ACTION) =>
        isOwner || granted.has(`${menuId}::${action}`),
    };
  }, [data, isLoading, isError]);
};

export const useSaveAccessPolicy = () => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationKey: [...ACCESS_KEY, "save"],
    mutationFn: (payload: ISaveAccessPolicyPayload) =>
      projectAccessService.saveAccessPolicy(payload),
    onSuccess: () => {
      // Both sides of the pair: the edited member's policy, and the caller's own access — an
      // owner editing their way through the list should not be served a stale sidebar.
      queryClient.invalidateQueries({ queryKey: ACCESS_KEY });
      queryClient.invalidateQueries({ queryKey: ["people"] });
    },
  });
};

/** What an owner can grant per environment (SPEC36 `ProjectAccess/Features`). Owner only. */
export const useProjectFeatures = (projectGroupId?: string, enabled = true) =>
  useQuery({
    queryKey: [...ACCESS_KEY, "features", projectGroupId],
    queryFn: () => projectAccessService.getFeatures(projectGroupId as string),
    enabled: enabled && Boolean(projectGroupId),
    // The list changes only when a service's list document does.
    staleTime: 5 * 60 * 1000,
  });

/** Saves a person's access from the owner's screen; refreshes people and access as before. */
export const useSaveProjectAccess = () => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationKey: [...ACCESS_KEY, "save-project-access"],
    mutationFn: (payload: ISaveProjectAccessPayload) =>
      projectAccessService.saveProjectAccess(payload),
    // Returned, so mutateAsync resolves only once the person's rows are fresh: an edit right after the save starts
    // from the saved state, not from the list before it. A failed refetch does not reject (throwOnError is off).
    onSuccess: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: ACCESS_KEY }),
        queryClient.invalidateQueries({ queryKey: ["people"] }),
      ]),
  });
};

/**
 * One page of the project's access history (SPEC38). Owner only, and only while the tab is open:
 * the People page sends no history request before that (§5).
 */
export const useProjectAccessHistory = (query: IAccessHistoryQuery, enabled: boolean) =>
  useQuery({
    queryKey: [...PROJECT_ACCESS_HISTORY_KEY, query],
    queryFn: () => projectAccessService.getHistory(query),
    enabled: enabled && Boolean(query.projectGroupId),
    placeholderData: keepPreviousData,
  });
