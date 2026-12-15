import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { currentTenant } from "@/modules/logic/function-app/services/fn-service.client";
import {
  createFunctionPermission,
  lookupFunctionPermissions,
} from "@/modules/logic/function-app/services/function-permission.service";

export const PERMISSION_LOOKUP_KEY = [FUNCTION_APP_QUERY_KEY, "permission-lookup"] as const;
const ACCESS_KEY = [FUNCTION_APP_QUERY_KEY, "access"] as const;

/** Which of the resources IAM has now (never cached long: a permission deleted in IAM shows at once). */
export const usePermissionLookup = (resources: readonly string[], enabled = true) => {
  const sorted = [...new Set(resources)].sort((a, b) => a.localeCompare(b));
  return useQuery({
    queryKey: [...PERMISSION_LOOKUP_KEY, ...sorted],
    queryFn: () => lookupFunctionPermissions(sorted),
    enabled: enabled && sorted.length > 0,
    retry: false,
    staleTime: 0,
  });
};

// The resource a function had when it went Public in this session: back to Private reuses it (the Public settings
// cannot keep `access`). Never guessed from IAM: an old function with the same name must not hand over its roles.
const lastResources = new Map<string, string>();
const memoryKey = (functionId: string) => `${currentTenant()}/${functionId}`;

export const rememberResource = (functionId: string, resource: string) => lastResources.set(memoryKey(functionId), resource);
export const rememberedResource = (functionId: string) => lastResources.get(memoryKey(functionId));
/** Tests only. */
export const forgetResources = () => lastResources.clear();

export interface ICreatePermission {
  functionId: string;
  /** A saved resource IAM does not have (Retry); none = a new name. */
  existing?: string;
}

/** Creates the function's permission in IAM; the lookups and the "Who can call" panel read again after. */
export const useCreateFunctionPermission = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ functionId, existing }: ICreatePermission) => {
      const resource = await createFunctionPermission(functionId, existing);
      rememberResource(functionId, resource);
      return resource;
    },
    onSettled: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: PERMISSION_LOOKUP_KEY }),
        queryClient.invalidateQueries({ queryKey: ACCESS_KEY }),
      ]),
  });
};
