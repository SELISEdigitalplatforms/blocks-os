import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { loginPolicyService } from "@blocks-idp/authentication/services/login-policy.service";
import type {
  IGetTenantLoginPolicyResponse,
  ITenantLoginPolicy,
} from "@blocks-idp/authentication/models/login-policy.model";
import { locksEveryone } from "@blocks-idp/authentication/utils/login-policy.util";

const QUERY_KEY = ["authentication", "login-policy"] as const;

const useTenantId = () => useProjectStore().selectedProject?.tenantId || "";

// The endpoint resolves the tenant from the token, so the tenant is part of the key.
export const useGetTenantLoginPolicy = (enabled: boolean = true) => {
  const tenantId = useTenantId();
  return useQuery({
    queryKey: [...QUERY_KEY, tenantId],
    queryFn: () => loginPolicyService.getTenantPolicy(),
    enabled: enabled && !!tenantId,
  });
};

/** How a save of the Sign-in methods card ended (spec os#660 §6.3.3). */
export type SaveLoginPolicyResult =
  | { status: "saved"; policy: ITenantLoginPolicy }
  | { status: "not-loaded" }
  | { status: "locked" }
  | { status: "refused"; errors?: Record<string, string> | null };

/** The latest stored policy, read once and never from the cache; undefined when it cannot be read. */
const readLatestPolicy = async (): Promise<IGetTenantLoginPolicyResponse | undefined> => {
  try {
    const response = await loginPolicyService.getTenantPolicy();
    return response?.isSuccess && response.loginPolicy ? response : undefined;
  } catch {
    return undefined;
  }
};

/**
 * Saves only the switches the admin changed: reads the latest stored values once, puts the
 * changes on top and sends the result (spec os#660 §6.3.3). IAM stores what it is sent, so the
 * cache then holds the saved values and no read follows.
 */
export const useSaveTenantLoginPolicy = () => {
  const queryClient = useQueryClient();
  const queryKey = [...QUERY_KEY, useTenantId()];
  return useMutation({
    mutationKey: [...QUERY_KEY, "save"],
    // Offline, React Query would hold the save until the browser is back, and Save would hang.
    networkMode: "always",
    mutationFn: async (changes: Partial<ITenantLoginPolicy>): Promise<SaveLoginPolicyResult> => {
      const latest = await readLatestPolicy();
      if (!latest) return { status: "not-loaded" };

      // An older read that is still running must not replace these values when it ends.
      await queryClient.cancelQueries({ queryKey, exact: true });
      queryClient.setQueryData<IGetTenantLoginPolicyResponse>(queryKey, latest);

      const policy: ITenantLoginPolicy = { ...latest.loginPolicy, ...changes };
      if (locksEveryone(policy)) return { status: "locked" };

      const response = await loginPolicyService.saveTenantPolicy(policy);
      if (!response.isSuccess) return { status: "refused", errors: response.errors };

      await queryClient.cancelQueries({ queryKey, exact: true });
      queryClient.setQueryData<IGetTenantLoginPolicyResponse>(queryKey, {
        ...latest,
        loginPolicy: policy,
      });
      return { status: "saved", policy };
    },
  });
};
