import { useCallback } from "react";
import { useNavigate } from "react-router";
import { useStartImpersonation } from "@seliseblocks/genesis-os/hooks";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import type { IProject } from "@/models/project.model";

/** Enter an environment through the same impersonation flow as its environment card. */
export function useEnterEnvironment() {
  const navigate = useNavigate();
  const { mutateAsync: startImpersonation } = useStartImpersonation();
  const { setSelectedProject, setTenantGroup } = useProjectStore();
  return useCallback(
    async (project: IProject) => {
      if (project.isDisabled) return;
      await startImpersonation({ targeted_tenant_id: project.tenantId });
      setTenantGroup(project.tenantGroupId);
      setSelectedProject(project);
      navigate(`/app/${project.itemId}/dashboard`);
    },
    [navigate, startImpersonation, setSelectedProject, setTenantGroup],
  );
}
