import { useImpersonateStore, useProjectStore } from "@seliseblocks/genesis-os";

type ImpersonateState = ReturnType<typeof useImpersonateStore.getState>;

/**
 * The project the console's token is scoped to, or null while it is unknown. The repository's convention
 * (`use-project.ts` `useGetProject`): the impersonated tenant while impersonating, otherwise the original one, and only
 * once the impersonation state is initialized. A window whose shared session was taken by another window or the
 * console (`detachedReason`) has no project of its own: its requests would run in someone else's project (C9).
 */
export const tokenProjectOf = (state: ImpersonateState): string | null => {
  if (!state.isInitialized || state.detachedReason) return null;
  const tenantId = state.isImpersonated ? state.impersonatedTenantId : state.originalTenantId;
  if (!tenantId) return null;
  return tenantId;
};

export const currentTokenProject = (): string | null =>
  tokenProjectOf(useImpersonateStore.getState());

/** The project's name for the toasts: the selected project when it is that project, else the project list, else the key. */
export const projectNameOf = (projectKey: string): string => {
  const { selectedProject, projects } = useProjectStore.getState();
  if (selectedProject?.tenantId === projectKey && selectedProject.name) return selectedProject.name;
  const listed = projects?.find((project) => project.tenantId === projectKey)?.name;
  if (listed) return listed;
  return projectKey;
};
