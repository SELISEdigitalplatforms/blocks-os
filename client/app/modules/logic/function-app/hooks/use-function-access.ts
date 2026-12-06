import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { roleService } from "@blocks-idp/iam/services/role.service";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  ACCESS_PAGE_SIZE,
  functionAccessService,
} from "@/modules/logic/function-app/services/function-access.service";
import type { IAccessPage } from "@/modules/logic/function-app/types/function-access.types";
import { iamService } from "@/modules/logic/workflow/services/iam.service";

/** The IAM organization every project has. */
export const DEFAULT_ORGANIZATION = "default";

const ACCESS_KEY = [FUNCTION_APP_QUERY_KEY, "access"] as const;

const nextPage = <T>(last: IAccessPage<T>) =>
  (last.page + 1) * ACCESS_PAGE_SIZE < last.total ? last.page + 1 : undefined;

/** Wait (ms) before asking again while the server does not have the settings' resource yet (saved a moment after a change). */
export const WAIT_FOR_SAVE_MS = 1500;

/** The panel data of one function in one organization, for the settings' resource (off without one). */
export const useFunctionAccessPanel = (functionId: string, organizationId: string, resource: string) =>
  useQuery({
    queryKey: [...ACCESS_KEY, functionId, organizationId, "panel"],
    queryFn: () => functionAccessService.getPanel(functionId, organizationId),
    enabled: resource.length > 0,
    retry: false,
    refetchInterval: (current) => (current.state.data && current.state.data.resource !== resource ? WAIT_FOR_SAVE_MS : false),
  });

/** Roles of the organization by text, a page at a time (more load as the list scrolls). */
export const useAccessRoleSearch = (functionId: string, organizationId: string, search: string, enabled: boolean) =>
  useInfiniteQuery({
    queryKey: [...ACCESS_KEY, functionId, organizationId, "roles", search],
    queryFn: ({ pageParam }) => functionAccessService.searchRoles({ functionId, organizationId, search, page: pageParam }),
    initialPageParam: 0,
    getNextPageParam: nextPage,
    enabled,
    retry: false,
  });

/** Users who hold the permission directly, by text, a page at a time. */
export const useAccessUserSearch = (functionId: string, organizationId: string, search: string, enabled: boolean) =>
  useInfiniteQuery({
    queryKey: [...ACCESS_KEY, functionId, organizationId, "users", search],
    queryFn: ({ pageParam }) => functionAccessService.searchUsers({ functionId, organizationId, search, page: pageParam }),
    initialPageParam: 0,
    getNextPageParam: nextPage,
    enabled,
    retry: false,
  });

export interface IOrganizationOption {
  value: string;
  label: string;
}

/** `default` and the project's organizations (first 50 from IAM) for the organization picker. */
export const useOrganizationOptions = () =>
  useQuery({
    queryKey: [...ACCESS_KEY, "organizations"],
    queryFn: async (): Promise<IOrganizationOption[]> => {
      const res = await iamService.getOrganizations({ page: 0, pageSize: 50 });
      const others = (res?.organizations ?? [])
        .filter((org) => typeof org?.itemId === "string" && org.itemId !== DEFAULT_ORGANIZATION)
        .map((org) => ({ value: org.itemId, label: org.name || org.itemId }));
      return [{ value: DEFAULT_ORGANIZATION, label: DEFAULT_ORGANIZATION }, ...others];
    },
    staleTime: 5 * 60 * 1000,
    retry: false,
  });

export interface IRoleAccessChange {
  slug: string;
  give: boolean;
}

/**
 * Gives or takes the function's permission from a role through IAM's own role assign (`roles/assign-permissions`, IAM
 * checks `blocks-iam::iam::mutate-roles` and the caller's grant scope). IAM answers 200 with `success: false` and errors
 * when it refuses; that is thrown so the panel can show it.
 */
export const useRoleAccessChange = (functionId: string, organizationId: string, permissionId: string | null) => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ slug, give }: IRoleAccessChange) => {
      if (!permissionId) throw new Error("The permission is not in IAM yet.");
      const ids = [permissionId];
      const answer = (await roleService.setRoles({
        slug,
        organizationId,
        addPermissions: give ? ids : [],
        removePermissions: give ? [] : ids,
      })) as unknown as { success?: boolean; errors?: Record<string, string> } | undefined;
      if (answer?.success === false) throw new Error(Object.values(answer.errors ?? {})[0] ?? "IAM refused the change.");
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: [...ACCESS_KEY, functionId, organizationId] }),
  });
};
