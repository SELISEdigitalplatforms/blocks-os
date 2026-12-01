import { consoleText } from "@/pages/console/console-text";
import { Building2, FolderPlus } from "lucide-react";
import { useGetProjects } from "@seliseblocks/genesis-os/hooks";
import {
  CommandPalette,
  resolveSharedCommands,
  useThemePaletteActions,
  type CommandDef,
  type PaletteAction,
} from "./palette";
import { useOpenEnvironment } from "./use-open-environment";
import { countOwnedProjectGroups, MAX_OWNED_PROJECT_GROUPS } from "./project-list-utils";

type ConsoleCommandsProps = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  showCity: boolean;
  onToggleCity: () => void;
};

const CREATE_PROJECT: CommandDef = {
  id: "create-project",
  layer: "console",
  group: "Projects",
  get name() {
    return consoleText("PALETTE_CREATE_PROJECT");
  },
  get desc() {
    return consoleText("PALETTE_START_A_NEW_PROJECT");
  },
  icon: FolderPlus,
  needs: "none",
  keywords: ["new"],
  shortcut: { mod: true, shift: true, key: "y" },
  kind: "navigate",
  path: () => "/app/create-project",
};

export function ConsoleCommands({
  open,
  onOpenChange,
  showCity,
  onToggleCity,
}: ConsoleCommandsProps) {
  const { data: projectGroups, isError } = useGetProjects({ enabled: open });
  const enterEnvironment = useOpenEnvironment();
  const themeActions = useThemePaletteActions();
  const commands = resolveSharedCommands("console");
  // The page and its palette share the owned-project quota; shared projects do not count.
  if (!isError && countOwnedProjectGroups(projectGroups ?? []) < MAX_OWNED_PROJECT_GROUPS) {
    commands.all.push({ def: CREATE_PROJECT, scopeId: "", isCurrentLayer: true });
  }
  const actions: PaletteAction[] = [
    {
      id: "toggle-workspace-city",
      group: "Workspace",
      name: showCity
        ? consoleText("PALETTE_HIDE_WORKSPACE_CITY")
        : consoleText("PALETTE_SHOW_WORKSPACE_CITY"),
      desc: showCity
        ? consoleText("PALETTE_PUT_AWAY_THE_3D_CITY_OF_YOUR_PROJECTS_ON_THE_CONSOLE")
        : consoleText("PALETTE_BRING_UP_THE_3D_CITY_OF_YOUR_PROJECTS_ON_THE_CONSOLE"),
      icon: Building2,
      keywords: ["city", "workspace", "glance", "map", "3d", "2d", "skyline", "towers", "toggle"],
      shortcut: { mod: true, shift: true, key: "l" },
      run: onToggleCity,
    },
    ...themeActions,
  ];

  return (
    <CommandPalette
      open={open}
      onOpenChange={onOpenChange}
      layer="console"
      commands={{ ...commands, scope: { layer: "console" } }}
      projectGroups={isError ? [] : projectGroups}
      onEnterEnvironment={enterEnvironment}
      actions={actions}
    />
  );
}
