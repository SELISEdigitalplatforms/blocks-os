import { useMemo } from "react";
import { useGetProjects } from "@/hooks/use-project";
import { environmentOptions } from "@/constants/environment-options";

export interface ProjectEnvironmentItem {
  tenantId: string;
  environment: string;
}

/** Every environment of the project, once each, in the usual order (Development, Staging, …). */
export const useProjectEnvironments = (tenantGroupId: string | undefined, enabled = true) => {
  const { data: environmentList, isLoading } = useGetProjects({
    tenantGroupId: tenantGroupId ?? "",
    enabled: enabled && !!tenantGroupId,
  });

  const environments = useMemo<ProjectEnvironmentItem[]>(() => {
    const group = environmentList?.[0];
    const all = [...(group?.projects ?? []), ...(group?.nonSharedProject ?? [])];
    const unique = all.filter(
      (project, index) => all.findIndex((other) => other.tenantId === project.tenantId) === index,
    );
    const rank = (environment: string) => {
      const index = environmentOptions.findIndex((option) => option.value === environment);
      return index === -1 ? environmentOptions.length : index;
    };
    return unique
      .map((project) => ({ tenantId: project.tenantId, environment: project.environment }))
      .sort((a, b) => rank(a.environment) - rank(b.environment));
  }, [environmentList]);

  return { environments, environmentList, isLoading };
};
