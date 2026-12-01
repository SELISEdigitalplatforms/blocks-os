import { projectText } from "@/layouts/project-overview/project-text";
import { useEnterEnvironment } from "@/hooks/use-enter-environment";
import { Building2 } from "lucide-react";
import { useParams } from "react-router";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { createStorage } from "@seliseblocks/genesis-os/utils";
import type { Menu } from "@seliseblocks/genesis-os/types";
import { useGetProjects } from "@/hooks/use-project";
import { useProjectPermissions } from "@/hooks/use-project-access";
import type { IProject } from "@/models/project.model";
import {
  CommandPalette,
  SHARED_COMMANDS,
  useThemePaletteActions,
  type PaletteAction,
  type ResolvedCommand,
} from "@/pages/console/palette";
import { PROJECT_COMMANDS } from "./project-command-registry";

const cityStorage = createStorage("local", { prefix: "console" });

export function ProjectCommands({
  open,
  onOpenChange,
  menus,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  menus: Extract<Menu, { type: "menu" }>[];
}) {
  const { tenantGroupId } = useParams();
  const selectedProject = useProjectStore((state) => state.selectedProject);
  const { data: projects } = useGetProjects({ enabled: open });
  const { data: environments } = useGetProjects({
    tenantGroupId,
    enabled: open && !!tenantGroupId,
  });
  const { can, isOwner } = useProjectPermissions(tenantGroupId);
  const enterEnvironment = useEnterEnvironment();
  const themeActions = useThemePaletteActions();
  const all: ResolvedCommand[] = [];
  const elsewhere: ResolvedCommand[] = [];
  for (const def of [...SHARED_COMMANDS, ...PROJECT_COMMANDS]) {
    if (def.needs === "project" && !tenantGroupId) continue;
    if (def.ownerOnly && !isOwner) continue;
    if (def.grant && !can(def.grant[0], def.grant[1])) continue;
    const current = def.layer === "project";
    const resolved = {
      def,
      scopeId: def.needs === "project" ? tenantGroupId! : "",
      isCurrentLayer: current,
    };
    if (def.crossLayerOnly ? !current : current) all.push(resolved);
    else if (!def.crossLayerOnly) elsewhere.push(resolved);
  }
  const cityVisible = cityStorage.get<boolean>("workspaceCity") === true;
  const actions: PaletteAction[] = [
    {
      id: "toggle-workspace-city",
      group: "Workspace",
      name: cityVisible
        ? projectText("UI_HIDE_WORKSPACE_CITY")
        : projectText("UI_SHOW_WORKSPACE_CITY"),
      desc: cityVisible
        ? projectText("UI_PUT_AWAY_THE_3D_CITY_OF_YOUR_PROJECTS_ON_THE_CONSOLE")
        : projectText("UI_BRING_UP_THE_3D_CITY_OF_YOUR_PROJECTS_ON_THE_CONSOLE"),
      icon: Building2,
      keywords: ["city", "workspace", "3d", "2d", "skyline"],
      shortcut: { mod: true, shift: true, key: "l" },
      run: ({ navigate }) => {
        cityStorage.set("workspaceCity", !cityVisible);
        if (!cityVisible) navigate("/app/console");
      },
    },
    ...themeActions,
  ];
  return (
    <CommandPalette
      open={open}
      onOpenChange={onOpenChange}
      layer="project"
      commands={{
        all,
        elsewhere,
        scope: {
          layer: "project",
          tenantGroupId,
          projectName: environments?.[0]?.projects?.[0]?.name ?? selectedProject?.name,
        },
      }}
      sections={[
        {
          id: "project",
          items: menus.map((menu) => ({
            id: menu.id,
            name: menu.name,
            path: menu.path,
            icon: menu.icon,
            desc: menu.desc,
          })),
        },
      ]}
      selectedTenantGroup={tenantGroupId}
      selectedProject={selectedProject}
      projectGroups={projects}
      currentGroupEnvironments={environments}
      onEnterEnvironment={(environment) => enterEnvironment(environment as IProject)}
      actions={actions}
    />
  );
}
