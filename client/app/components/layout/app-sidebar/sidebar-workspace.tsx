import { useParams } from "react-router";
import { FolderOpen } from "lucide-react";
import { useGetProject } from "@/hooks/use-project";
import { useImpersonateStore, useProjectStore } from "@seliseblocks/genesis-os/store";
import { useGetProjects } from "@/hooks/use-project";
import { ProjectSwitcher } from "@/layouts/project-overview/project-switcher";

/**
 * The workspace scope shown above the main navigation. The picker contains
 * environments beneath each project; on project-overview there is no selected
 * environment to display in its trigger.
 */
export function SidebarWorkspace({
  onNavigate,
}: {
  /** Closes a mobile drawer after a switch also navigates. */
  onNavigate?: () => void;
}) {
  const params = useParams();
  const { selectedProject } = useProjectStore();
  const isImpersonated = useImpersonateStore((state) => state.isImpersonated);
  const { data: projectData } = useGetProject();

  const isProjectOverview = Boolean(params.tenantGroupId);
  const fetchedProject = projectData?.data;
  const activeProject =
    !isProjectOverview && isImpersonated && fetchedProject?.itemId === params.itemId
      ? fetchedProject
      : undefined;
  const selectedRouteProject =
    !isProjectOverview && isImpersonated && selectedProject?.itemId === params.itemId
      ? selectedProject
      : undefined;

  // The URL's tenant-group id is the one true source for "which project is this" on
  // project-overview. The store's flattened `projects` list is repopulated by whichever
  // `useGetProjects` call anywhere in the app resolved most recently — reading it here used
  // to show a stale, unrelated project's name on the very first paint.
  const currentTenantGroupId = isProjectOverview
    ? params.tenantGroupId
    : (activeProject?.tenantGroupId ?? selectedRouteProject?.tenantGroupId ?? undefined);

  // Same query key `ProjectOverviewRoute` already fetches for this tenant group, so this
  // shares its cache rather than adding a request — it just gives the sidebar a copy of the
  // data scoped correctly to the group in the URL instead of an arbitrary global fallback.
  const { data: groupData } = useGetProjects({
    tenantGroupId: currentTenantGroupId,
    enabled: isProjectOverview && Boolean(currentTenantGroupId),
  });

  const currentProject = isProjectOverview
    ? groupData?.find((group) => group.tenantGroupId === currentTenantGroupId)?.projects?.[0]
    : (activeProject ?? selectedRouteProject);
  const projectName = currentProject?.name;
  const currentItemId = isProjectOverview ? undefined : currentProject?.itemId;
  const environment = isProjectOverview ? undefined : currentProject?.environment;

  if (!projectName) return null;

  return (
    <section className="pb-2 pt-3">
      <p className="px-3 pb-1 text-[10px] font-semibold uppercase tracking-[0.1em] text-primary">
        Current Workspace
      </p>
      <div className="grid min-w-0 grid-cols-[16px_minmax(0,1fr)] items-center gap-x-2.5 px-3 py-1">
        <FolderOpen aria-hidden="true" className="h-4 w-4 text-primary" />
        <div className="min-w-0">
          <ProjectSwitcher
            projectName={projectName}
            currentTenantGroupId={currentTenantGroupId}
            currentItemId={currentItemId}
            currentEnvironment={environment}
            showEnvironments={!isProjectOverview}
            onNavigate={onNavigate}
          />
        </div>
      </div>
    </section>
  );
}
