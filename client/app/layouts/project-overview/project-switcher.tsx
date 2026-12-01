import { projectText } from "@/layouts/project-overview/project-text";
import { useEnterEnvironment } from "@/hooks/use-enter-environment";
import { useState } from "react";
import { Check, ChevronRight, ChevronsUpDown, LayoutGrid } from "lucide-react";
import { useNavigate } from "react-router";
import {
  Command,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui-kits/command/command";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { environmentFill, EnvironmentSwatch } from "@/pages/console/folder-3d";
import { formatDistanceToNowStrict } from "date-fns";
import { PickerEmpty, PickerLoading } from "@/pages/console/palette";
import { environmentOptions } from "@/constants/environment-options";
import { useGetProjects } from "@/hooks/use-project";
import { cn } from "@/lib/utils";
import { canOpenProject, projectLandingPath } from "@/lib/project-landing";
import type { IProject, IProjectGroup } from "@/models/project.model";

type ProjectSwitcherProps = {
  projectName: string;
  currentTenantGroupId?: string;
  currentItemId?: string;
  currentEnvironment?: string;
  showEnvironments?: boolean;
  /** Closes a mobile drawer after a switch also navigates. */
  onNavigate?: () => void;
};

const environmentOption = (value: string) =>
  environmentOptions.find((option) => option.value === value);
const environmentLabel = (value: string) => environmentOption(value)?.label ?? value;
/** "2 hours ago", or nothing for a date the API didn't send. */
const updatedLabel = (value?: string) => {
  const timestamp = value ? Date.parse(value) : NaN;
  return Number.isFinite(timestamp)
    ? formatDistanceToNowStrict(timestamp, { addSuffix: true })
    : null;
};
const groupName = (group: IProjectGroup) =>
  group.projects[0]?.name ??
  group.nonSharedProject?.[0]?.name ??
  projectText("UI_UNTITLED_PROJECT");

const orderedEnvironments = (group: IProjectGroup) =>
  [...group.projects].sort(
    (a, b) =>
      (environmentOption(a.environment)?.index ?? 99) -
      (environmentOption(b.environment)?.index ?? 99),
  );

function ProjectChoices({
  group,
  isCurrentProject,
  currentItemId,
  showEnvironments,
  onSelectProject,
  onSelectEnvironment,
}: {
  group: IProjectGroup;
  isCurrentProject: boolean;
  currentItemId?: string;
  showEnvironments: boolean;
  onSelectProject: () => void;
  onSelectEnvironment: (project: IProject) => void;
}) {
  const name = groupName(group);
  const environments = showEnvironments ? orderedEnvironments(group) : [];
  const projectCanOpen = canOpenProject(group);

  return (
    <CommandGroup className="border-b border-border/60 last:border-b-0">
      <CommandItem
        value={name}
        aria-label={projectText("UI_SELECT_VALUE_PROJECT", { value0: String(name) })}
        disabled={showEnvironments && !projectCanOpen}
        onSelect={!showEnvironments || projectCanOpen ? onSelectProject : undefined}
        className="gap-2.5 rounded-md p-2.5 transition-colors data-[selected='true']:bg-primary/15"
      >
        <span className="min-w-0 flex-1 truncate text-sm font-medium" title={name}>
          {name}
        </span>
        {isCurrentProject ? (
          <Check
            aria-label={projectText("UI_CURRENT_PROJECT")}
            className="h-3.5 w-3.5 shrink-0 text-primary"
          />
        ) : null}
      </CommandItem>

      {environments.map((project) => {
        const label = environmentLabel(project.environment);
        return (
          // The console cards' dropdown row: a swatch in the environment's shade, its name, when
          // it last changed, and a tick for the one you're in or an arrow for the rest.
          <CommandItem
            key={project.itemId}
            value={`${name} environment ${project.itemId}`}
            aria-label={projectText("UI_VALUE_IN_VALUE", {
              value0: String(label),
              value1: String(name),
            })}
            onSelect={() => onSelectEnvironment(project)}
            className="group/env gap-2.5 rounded-sm py-2 pl-7 pr-2.5 transition-colors data-[selected='true']:bg-surface-warm"
          >
            <EnvironmentSwatch
              environment={project.environment}
              disabled={Boolean(project.isDisabled)}
              className="h-3 w-3"
            />
            <span className="min-w-0 flex-1 truncate text-[13px] font-medium text-high-emphasis">
              {label}
            </span>
            {updatedLabel(project.lastUpdatedDate) && (
              <span className="shrink-0 text-[11px] text-muted-foreground">
                {updatedLabel(project.lastUpdatedDate)}
              </span>
            )}
            {project.itemId === currentItemId ? (
              <Check
                aria-label={projectText("UI_CURRENT_ENVIRONMENT")}
                className="h-3.5 w-3.5 shrink-0 text-primary"
              />
            ) : (
              <ChevronRight
                aria-hidden="true"
                className="h-3.5 w-3.5 shrink-0 text-muted-foreground transition-transform duration-150 group-data-[selected=true]/env:translate-x-0.5 group-data-[selected=true]/env:text-high-emphasis"
              />
            )}
          </CommandItem>
        );
      })}
    </CommandGroup>
  );
}

/** One picker for projects and the environments nested beneath each project. */
export function ProjectSwitcher({
  projectName,
  currentTenantGroupId,
  currentItemId,
  currentEnvironment,
  showEnvironments = true,
  onNavigate,
}: ProjectSwitcherProps) {
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState("");
  const navigate = useNavigate();
  const enterEnvironment = useEnterEnvironment();
  const { data, isLoading } = useGetProjects({ enabled: open });

  const groups = [...(data ?? [])]
    .filter((group) => canOpenProject(group) || group.projects.length > 0)
    .sort((a, b) => groupName(a).localeCompare(groupName(b)));
  const ordered = [
    ...groups.filter((group) => group.tenantGroupId === currentTenantGroupId),
    ...groups.filter((group) => group.tenantGroupId !== currentTenantGroupId),
  ];
  const normalizedSearch = search.trim().toLocaleLowerCase();
  const matchingGroups = normalizedSearch
    ? ordered.filter((group) => groupName(group).toLocaleLowerCase().includes(normalizedSearch))
    : ordered;

  const closePicker = () => {
    setOpen(false);
    setSearch("");
  };

  const handleSelectProject = (group: IProjectGroup) => {
    closePicker();
    if (group.tenantGroupId === currentTenantGroupId && !currentItemId) return;
    onNavigate?.();
    if (!canOpenProject(group)) {
      const firstEnvironment = orderedEnvironments(group)[0];
      if (firstEnvironment) {
        enterEnvironment(firstEnvironment).catch((error) => {
          console.error("Failed to switch environment", error);
        });
      }
      return;
    }
    navigate(projectLandingPath(group));
  };

  const handleSelectEnvironment = (project: IProject) => {
    closePicker();
    if (project.itemId === currentItemId) return;
    onNavigate?.();
    enterEnvironment(project).catch((error) => {
      console.error("Failed to switch environment", error);
    });
  };

  const handleViewAllProjects = () => {
    closePicker();
    onNavigate?.();
    navigate("/app/console");
  };

  return (
    <Popover
      open={open}
      onOpenChange={(nextOpen) => {
        setOpen(nextOpen);
        if (!nextOpen) setSearch("");
      }}
    >
      <PopoverTrigger asChild>
        <button
          type="button"
          aria-label={projectText("UI_SWITCH_PROJECT_OR_ENVIRONMENT")}
          aria-haspopup="listbox"
          aria-expanded={open}
          className={cn(
            "flex w-full min-w-0 items-center gap-1.5 rounded-md py-1 text-left",
            "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
          )}
        >
          <span className="min-w-0 flex-1">
            <span
              className="block truncate text-[13px] font-semibold leading-tight text-high-emphasis"
              title={projectName}
            >
              {projectName}
            </span>
            {currentEnvironment ? (
              // The environment you're in, as the same filled tag the console cards use.
              <span
                className="mt-1 inline-flex h-5 max-w-full items-center rounded-[5px] px-2 text-[11px] font-medium shadow-[inset_0_-1px_0_rgb(0_0_0/0.1)]"
                style={{
                  backgroundColor: environmentFill(currentEnvironment).top,
                  color: environmentFill(currentEnvironment).text,
                }}
              >
                <span className="truncate">{environmentLabel(currentEnvironment)}</span>
              </span>
            ) : null}
          </span>
          <ChevronsUpDown
            aria-hidden="true"
            className="h-3.5 w-3.5 shrink-0 text-muted-foreground"
          />
        </button>
      </PopoverTrigger>
      <PopoverContent align="start" sideOffset={6} className="w-[320px] p-0">
        <Command shouldFilter={false}>
          <CommandInput
            placeholder={projectText("UI_FIND_A_PROJECT")}
            value={search}
            onValueChange={setSearch}
          />
          <CommandList className="max-h-80">
            {isLoading ? (
              <PickerLoading />
            ) : groups.length === 0 ? (
              <PickerEmpty message={projectText("UI_NO_PROJECTS_YET")} />
            ) : matchingGroups.length === 0 ? (
              <PickerEmpty message={projectText("UI_NO_MATCHING_PROJECTS")} />
            ) : (
              matchingGroups.map((group) => (
                <ProjectChoices
                  key={group.tenantGroupId}
                  group={group}
                  isCurrentProject={group.tenantGroupId === currentTenantGroupId}
                  currentItemId={currentItemId}
                  showEnvironments={showEnvironments}
                  onSelectProject={() => handleSelectProject(group)}
                  onSelectEnvironment={handleSelectEnvironment}
                />
              ))
            )}
          </CommandList>
        </Command>
        <button
          type="button"
          onClick={handleViewAllProjects}
          className="flex items-center gap-2 border-t border-border px-3 py-2.5 text-left text-xs text-muted-foreground transition-colors hover:bg-surface-warm hover:text-high-emphasis"
        >
          <LayoutGrid aria-hidden="true" className="h-3.5 w-3.5" />
          {projectText("UI_BROWSE_ALL_PROJECTS")}
        </button>
      </PopoverContent>
    </Popover>
  );
}
