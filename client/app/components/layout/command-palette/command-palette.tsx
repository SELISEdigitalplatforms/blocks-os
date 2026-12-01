import { useParams } from "react-router";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { useEnterEnvironment } from "@/hooks/use-enter-environment";
import { useGetProjects } from "@/hooks/use-project";
import { useProjectPermissions } from "@/hooks/use-project-access";
import { PROJECT_COMMANDS } from "@/layouts/project-overview/project-command-registry";
import type { IProject } from "@/models/project.model";
import { type NavSection } from "@/models/nav-models";
import {
  CommandPalette as CommandPaletteEngine,
  SHARED_COMMANDS,
  useCommandLayer,
  useThemePaletteActions,
  type ResolvedCommand,
} from "@/pages/console/palette";

type CommandPaletteProps = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** The current layer's sidebar destinations. Empty on the console, which has no sidebar. */
  sections?: NavSection[];
};

/**
 * This app's command palette for the Blocks One shell (`AppShell`): the OS palette engine in
 * `pages/console/palette`, given the OS registry resolved against the layer the user is standing
 * in, the projects, and the way in to an environment. The project shell resolves the same
 * registry the same way (`ProjectCommands`).
 */
export function CommandPalette({ open, onOpenChange, sections = [] }: CommandPaletteProps) {
  const layer = useCommandLayer();
  const { itemId } = useParams();
  const { selectedTenantGroup, selectedProject } = useProjectStore();
  const tenantGroupId = selectedTenantGroup ?? undefined;
  const enterEnvironment = useEnterEnvironment();
  const { can, isOwner } = useProjectPermissions(tenantGroupId);
  const themeActions = useThemePaletteActions();

  // Gated on `open`: the palette is mounted for the whole session.
  const { data: projectGroups } = useGetProjects({ enabled: open });
  const { data: currentGroupEnvironments } = useGetProjects({
    tenantGroupId,
    enabled: open && !!tenantGroupId,
  });

  const all: ResolvedCommand[] = [];
  const elsewhere: ResolvedCommand[] = [];
  for (const def of [...SHARED_COMMANDS, ...PROJECT_COMMANDS]) {
    if (def.needs === "project" && !tenantGroupId) continue;
    if (def.needs === "environment" && !itemId) continue;
    if (def.ownerOnly && !isOwner) continue;
    if (def.grant && !can(def.grant[0], def.grant[1])) continue;
    const scopeId =
      def.needs === "project" ? tenantGroupId! : def.needs === "environment" ? itemId! : "";
    const current = def.layer === layer;
    const resolved = { def, scopeId, isCurrentLayer: current };
    if (def.crossLayerOnly ? !current : current) all.push(resolved);
    else if (!def.crossLayerOnly) elsewhere.push(resolved);
  }

  return (
    <CommandPaletteEngine
      open={open}
      onOpenChange={onOpenChange}
      layer={layer}
      commands={{
        all,
        elsewhere,
        scope: {
          layer,
          tenantGroupId,
          itemId,
          projectName: currentGroupEnvironments?.[0]?.projects?.[0]?.name ?? selectedProject?.name,
        },
      }}
      sections={sections.map((section) => ({
        id: section.id,
        label: section.label,
        items: section.items.map((item) => ({
          id: item.id,
          name: item.name,
          path: item.path,
          icon: item.icon,
          desc: item.desc,
          paletteName: item.paletteName,
        })),
      }))}
      selectedTenantGroup={selectedTenantGroup}
      selectedProject={selectedProject}
      projectGroups={projectGroups}
      currentGroupEnvironments={currentGroupEnvironments}
      onEnterEnvironment={(environment) => enterEnvironment(environment as IProject)}
      actions={themeActions}
    />
  );
}
