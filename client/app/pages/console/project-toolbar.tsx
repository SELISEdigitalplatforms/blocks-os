import { consoleText } from "@/pages/console/console-text";
import { LayoutGrid, List, Search } from "lucide-react";
import type { ReactNode } from "react";
import type { ProjectViewMode } from "./use-project-list-state";
import { isApplePlatform } from "@/pages/console/keyboard-platform";

type ProjectToolbarProps = {
  /** The page's primary action (Create project), placed just left of the view switcher. */
  actions?: ReactNode;
  activeEnvironmentLabel?: string;
  onClearEnvironmentFilter?: () => void;
  onOpenCommands?: () => void;
  onViewModeChange: (value: ProjectViewMode) => void;
  showViewToggle?: boolean;
  viewMode: ProjectViewMode;
};

export const ProjectToolbar = ({
  actions,
  activeEnvironmentLabel,
  onClearEnvironmentFilter,
  onOpenCommands,
  onViewModeChange,
  showViewToggle = true,
  viewMode,
}: ProjectToolbarProps) => {
  return (
    <div
      className="flex flex-wrap items-center justify-between gap-3"
      aria-label={consoleText("PROJECT_SEARCH_AND_VIEW")}
    >
      <div className="flex w-full min-w-0 flex-wrap items-center gap-2 sm:w-auto">
        <button
          type="button"
          onClick={onOpenCommands}
          aria-label={consoleText("SEARCH_PROJECTS_ENVIRONMENTS_AND_COMMANDS")}
          aria-haspopup="dialog"
          data-frost="field"
          className="flex h-9 w-full min-w-0 items-center gap-2 rounded-sm bg-card px-3 text-left shadow-surface-ring focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring sm:w-[26rem] lg:w-[32rem]"
        >
          <Search className="h-4 w-4 shrink-0 text-muted-foreground" aria-hidden="true" />
          <span className="min-w-0 flex-1 truncate text-sm text-muted-foreground">
            {consoleText("SEARCH_PROJECTS_ENVIRONMENTS_AND_COMMANDS")}
          </span>
          <kbd className="hidden shrink-0 rounded border border-border px-1.5 py-0.5 font-mono text-[10px] text-muted-foreground sm:inline">
            {isApplePlatform() ? "⌘K" : "Ctrl+K"}
          </kbd>
        </button>
        {activeEnvironmentLabel && onClearEnvironmentFilter && (
          <button
            type="button"
            onClick={onClearEnvironmentFilter}
            aria-label={consoleText("CLEAR_ENVIRONMENT_FILTER", { label: activeEnvironmentLabel })}
            className="inline-flex h-9 items-center gap-2 rounded-sm bg-primary/10 px-3 text-sm font-medium text-primary hover:bg-primary/15"
          >
            {activeEnvironmentLabel}
            <span aria-hidden="true">×</span>
          </button>
        )}
      </div>
      <div className="flex items-center gap-2">
        {actions}
        {showViewToggle && (
          <div
            role="group"
            aria-label={consoleText("PROJECT_VIEW")}
            data-frost="field"
            className="flex h-9 rounded-sm bg-card p-0.5 shadow-surface-ring"
          >
            <button
              type="button"
              data-state={viewMode === "grid" ? "on" : "off"}
              aria-pressed={viewMode === "grid"}
              onClick={() => onViewModeChange("grid")}
              aria-label={consoleText("GRID_VIEW")}
              className="flex h-8 w-8 items-center justify-center rounded-[6px] text-muted-foreground hover:text-high-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring data-[state=on]:bg-surface-warm data-[state=on]:text-high-emphasis"
            >
              <LayoutGrid className="h-4 w-4" />
            </button>
            <button
              type="button"
              data-state={viewMode === "list" ? "on" : "off"}
              aria-pressed={viewMode === "list"}
              onClick={() => onViewModeChange("list")}
              aria-label={consoleText("LIST_VIEW")}
              className="flex h-8 w-8 items-center justify-center rounded-[6px] text-muted-foreground hover:text-high-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring data-[state=on]:bg-surface-warm data-[state=on]:text-high-emphasis"
            >
              <List className="h-4 w-4" />
            </button>
          </div>
        )}
      </div>
    </div>
  );
};
