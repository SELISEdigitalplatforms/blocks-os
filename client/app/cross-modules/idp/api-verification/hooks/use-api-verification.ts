import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { apiVerificationService } from "../services/api-verification.service";
import type {
  ApiVerificationChoice,
  IApiVerificationItem,
  IApiVerificationList,
} from "../models/api-verification.model";
import { choiceOf, hasCheck } from "../utils/api-verification-rows";

const MUTATION_KEY = ["api-verification", "change"] as const;

// The rules live in the environment of the token, so the open environment is part of the key.
export const useApiVerificationQueryKey = () => {
  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  return ["api-verification", "list", tenantId] as const;
};

/** One list request on load; searching and filtering happen in the browser (spec P5). */
export const useGetApiVerification = () => {
  const queryKey = useApiVerificationQueryKey();
  return useQuery({ queryKey, queryFn: () => apiVerificationService.list() });
};

export interface ApiVerificationChange {
  apiName: string;
  next: ApiVerificationChoice;
}

const withChoice = (
  list: IApiVerificationList | undefined,
  apiName: string,
  choice: ApiVerificationChoice,
): IApiVerificationList | undefined =>
  list && {
    ...list,
    apis: list.apis.map((api) => (api.apiName === apiName ? { ...api, ...choice } : api)),
  };

/**
 * Saves one API's whole rule at once, or deletes it when its last check goes off (which also resets
 * both options). The switch moves at once and goes back to the saved value when the server refuses.
 */
export const useChangeApiVerificationRule = () => {
  const queryClient = useQueryClient();
  const queryKey = useApiVerificationQueryKey();

  return useMutation({
    mutationKey: MUTATION_KEY,
    mutationFn: async ({ apiName, next }: ApiVerificationChange): Promise<void> => {
      if (hasCheck(next)) await apiVerificationService.save({ apiName, ...next });
      else await apiVerificationService.delete({ apiName });
    },
    onMutate: async ({ apiName, next }): Promise<{ saved?: ApiVerificationChoice }> => {
      await queryClient.cancelQueries({ queryKey });
      const saved = queryClient
        .getQueryData<IApiVerificationList>(queryKey)
        ?.apis.find((api: IApiVerificationItem) => api.apiName === apiName);
      queryClient.setQueryData<IApiVerificationList>(queryKey, (list) =>
        withChoice(list, apiName, next),
      );
      return { saved: saved ? choiceOf(saved) : undefined };
    },
    onError: (_error, { apiName }, context) => {
      if (!context?.saved) return;
      const saved = context.saved;
      queryClient.setQueryData<IApiVerificationList>(queryKey, (list) =>
        withChoice(list, apiName, saved),
      );
    },
    // One refresh once the last change in flight is done, so an early refresh cannot undo a later change.
    onSettled: () => {
      if (queryClient.isMutating({ mutationKey: MUTATION_KEY }) <= 1) {
        return queryClient.invalidateQueries({ queryKey });
      }
      return undefined;
    },
  });
};
