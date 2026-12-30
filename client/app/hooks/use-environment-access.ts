import { useMemo } from "react";
import { useImpersonateStore } from "@seliseblocks/genesis-os/store";
import { useGetProject } from "@/hooks/use-project";
import { useGetMyAccess } from "@/hooks/use-project-access";
import { accessFromGrants, type FeatureAccess } from "@/lib/feature-access/feature-access";

/**
 * The member's access in the environment in the address (SPEC37 §6.2).
 *
 * Asks only after the console has entered the environment, like the platform admin check: before
 * that the token still belongs to the console and the answer would be for the wrong tenant. One
 * `GetMyAccess` per environment, kept for 60 seconds; changing the page asks nothing.
 */
export const useEnvironmentAccess = (): FeatureAccess => {
  const { isInitialized, isImpersonated, impersonatedTenantId } = useImpersonateStore();
  const entered = isInitialized && isImpersonated && Boolean(impersonatedTenantId);

  const project = useGetProject();
  const projectGroupId = entered ? project.data?.data?.tenantGroupId : undefined;
  const access = useGetMyAccess(projectGroupId);

  return useMemo(() => {
    // Only a first load that fails is an error (C10). A failed background refresh keeps the earlier answer, so the
    // page someone works on is not replaced; the API checks every call anyway.
    const failed =
      (project.isError && !project.data) ||
      (access.isError && !access.data) ||
      access.data?.isSuccess === false;
    let status: FeatureAccess["status"] = "loading";
    if (failed) status = "error";
    else if (entered && access.data) status = "ready";
    const isOwner = status === "ready" && access.data?.isOwner === true;
    const grants =
      status === "ready" && impersonatedTenantId
        ? access.data?.environmentAccess?.[impersonatedTenantId]
        : [];
    const checks = accessFromGrants(grants, isOwner);
    return {
      status,
      isOwner,
      ownerName: access.data?.ownerName ?? null,
      environment: project.data?.data?.environment ?? null,
      ...checks,
      retry: () => {
        if (project.isError) void project.refetch();
        void access.refetch();
      },
    };
  }, [entered, impersonatedTenantId, project, access]);
};
