import { consoleText } from "@/pages/console/console-text";
import { Command } from "cmdk";
import { Box, ChevronRight, Filter, Folder, Layers, Plus, Search, User, X } from "lucide-react";
import { useNavigate } from "react-router";
import { useGetProjects } from "@seliseblocks/genesis-os/hooks";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { environmentOptions } from "@/constants/environment-options";
import {
  canOpenProject,
  countOwnedProjectGroups,
  MAX_OWNED_PROJECT_GROUPS,
} from "./project-list-utils";
import { useOpenEnvironment } from "./use-open-environment";
import { EnvironmentSwatch } from "./folder-3d";
import { useState, type ReactNode } from "react";

type ConsoleCommandsProps = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  showCity: boolean;
  onToggleCity: () => void;
  onEnvironmentFilterChange: (environment?: string) => void;
};

export function ConsoleCommands({
  open,
  onOpenChange,
  showCity,
  onToggleCity,
  onEnvironmentFilterChange,
}: ConsoleCommandsProps) {
  const navigate = useNavigate();
  const { data: groups = [], isLoading, isError } = useGetProjects({ enabled: open });
  const setTenantGroup = useProjectStore((state) => state.setTenantGroup);
  const openEnvironment = useOpenEnvironment();
  const [search, setSearch] = useState("");
  const run = (action: () => void) => {
    onOpenChange(false);
    setSearch("");
    action();
  };
  const item = (
    value: string,
    label: string,
    icon: ReactNode,
    action: () => void,
    disabled = false,
  ) => (
    <Command.Item
      key={value}
      value={`${value} ${label}`}
      disabled={disabled}
      onSelect={() => run(action)}
      className="console-command-item"
    >
      <span className="console-command-icon">{icon}</span>
      <span className="min-w-0 flex-1 truncate">{label}</span>
      <ChevronRight className="h-3.5 w-3.5 shrink-0 text-muted-foreground" aria-hidden="true" />
    </Command.Item>
  );

  return (
    <Dialog
      open={open}
      onOpenChange={(value) => {
        onOpenChange(value);
        if (!value) setSearch("");
      }}
    >
      <DialogContent
        hideCloseButton
        className="console-command-dialog gap-0 overflow-hidden rounded-lg p-0 sm:max-w-[620px]"
      >
        <DialogTitle className="sr-only">
          {consoleText("SEARCH_PROJECTS_ENVIRONMENTS_AND_COMMANDS")}
        </DialogTitle>
        <DialogDescription className="sr-only">
          {consoleText("TYPE_TO_SEARCH_USE_THE_ARROW_KEYS_TO_CHOOSE_A_RESULT_AND")}
        </DialogDescription>
        <Command label={consoleText("CONSOLE_COMMANDS")} loop>
          <div className="flex items-center gap-3 border-b border-border px-4">
            <Search className="h-4 w-4 shrink-0 text-primary" aria-hidden="true" />
            <Command.Input
              autoFocus
              value={search}
              onValueChange={setSearch}
              placeholder={consoleText("SEARCH_PROJECTS_ENVIRONMENTS_AND_COMMANDS")}
              className="h-14 min-w-0 flex-1 bg-transparent text-sm outline-none placeholder:text-muted-foreground"
            />
            <button
              type="button"
              onClick={() => onOpenChange(false)}
              aria-label={consoleText("CLOSE_COMMANDS")}
              className="rounded-sm p-1.5 text-muted-foreground hover:bg-surface-warm focus-visible:ring-2 focus-visible:ring-ring"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
          <Command.List className="max-h-[min(60svh,440px)] overflow-y-auto overscroll-contain p-2">
            <Command.Empty className="px-4 py-10 text-center text-sm text-muted-foreground">
              {isLoading
                ? consoleText("LOADING_PROJECTS")
                : isError
                  ? consoleText("COMMANDS_LOAD_ERROR")
                  : consoleText("NO_MATCHING_COMMANDS")}
            </Command.Empty>
            <Command.Group heading={consoleText("WORKSPACE")}>
              {item(
                "create project",
                consoleText("CREATE_PROJECT"),
                <Plus />,
                () => navigate("/app/create-project"),
                isLoading || isError || countOwnedProjectGroups(groups) >= MAX_OWNED_PROJECT_GROUPS,
              )}
              {item(
                `${showCity ? "hide" : "show"} workspace city`,
                consoleText(showCity ? "HIDE_WORKSPACE_CITY_ACTION" : "SHOW_WORKSPACE_CITY_ACTION"),
                <Box />,
                onToggleCity,
              )}
              {item("view profile", consoleText("VIEW_PROFILE"), <User />, () =>
                navigate("/app/profile"),
              )}
              {item("start migration", consoleText("START_MIGRATION"), <Layers />, () =>
                navigate("/app/data-migration"),
              )}
            </Command.Group>
            {groups.length > 0 && (
              <Command.Group heading={consoleText("PROJECTS")}>
                {groups.map((group) =>
                  item(
                    `view project ${group.projects[0]?.name ?? consoleText("UNNAMED_PROJECT")} ${group.tenantGroupId}`,
                    group.projects[0]?.name || consoleText("UNNAMED_PROJECT"),
                    <Folder />,
                    () => {
                      setTenantGroup(group.tenantGroupId);
                      navigate(`/app/project/${group.tenantGroupId}/environments`);
                    },
                    !canOpenProject(group),
                  ),
                )}
              </Command.Group>
            )}
            {groups.length > 0 && (
              <Command.Group heading={consoleText("ENVIRONMENTS")}>
                {groups.flatMap((group) =>
                  group.projects.map((environment) =>
                    item(
                      `open ${environment.name} ${environment.environment} ${environment.itemId}`,
                      `${environment.name} · ${environmentOptions.find((option) => option.value === environment.environment)?.label ?? environment.environment}`,
                      <EnvironmentSwatch
                        environment={environment.environment}
                        disabled={environment.isDisabled}
                        className="h-3 w-3"
                      />,
                      () => openEnvironment(environment),
                      Boolean(environment.isDisabled),
                    ),
                  ),
                )}
              </Command.Group>
            )}
            <Command.Group heading={consoleText("FILTER_PROJECTS")}>
              {item(
                "clear environment filter all projects",
                consoleText("SHOW_ALL_ENVIRONMENTS"),
                <Filter />,
                () => onEnvironmentFilterChange(),
              )}
              {environmentOptions.map(({ value, label }) =>
                item(
                  `filter ${label} ${value}`,
                  consoleText("SHOW_ENVIRONMENT_PROJECTS", { label }),
                  <EnvironmentSwatch environment={value} className="h-3 w-3" />,
                  () => onEnvironmentFilterChange(value),
                ),
              )}
            </Command.Group>
          </Command.List>
          <div className="flex items-center justify-between border-t border-border px-4 py-2.5 text-[11px] text-muted-foreground">
            <span>{consoleText("ARROW_KEYS_TO_NAVIGATE_ENTER_TO_OPEN")}</span>
            <span>{consoleText("ESC_TO_CLOSE")}</span>
          </div>
        </Command>
      </DialogContent>
    </Dialog>
  );
}
