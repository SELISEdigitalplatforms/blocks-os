import { consoleText } from "@/pages/console/console-text";
import { Card, CardTitle } from "@/pages/console/console-card";
import { cn } from "@/lib/utils";
import type { IProject, IProjectGroup } from "@/pages/console/console-models";
import { formatDistanceToNowStrict } from "date-fns";
import { Clock3, GitBranch } from "lucide-react";
import { useMemo } from "react";
import { Folder3D } from "@/pages/console/folder-3d";
import { MiniTower } from "./city/mini-tower";
import { ProjectAccessBadge } from "./project-access-badge";
import { ProjectEnvironments } from "./project-environments";
import { ProjectActionButton } from "./project-action-button";
import { ProjectRepositories } from "./project-repositories";

type ProjectCardProps = {
  project: IProject;
  projects: IProject[];
  isShared: boolean;
  description?: string | null;
  repositoryLinks?: string[];
  /**
   * Whether the viewer may open the project-overview shell.
   *
   * False for a shared project whose owner has granted no menu: that route admits nobody
   * without a grant and redirects straight back to the console, so the button reads as a
   * page that refuses to load rather than as a permissions boundary. Defaults to true —
   * an owner holds every menu implicitly.
   */
  canOpen?: boolean;
  /**
   * Draw the project as its building from the workspace city. Only while the city is up — the
   * building means nothing without it — otherwise the project's folder.
   */
  showBuilding?: boolean;
  /** Its tower is the one lifted in the console's city: the card highlights to match. */
  linked?: boolean;
  /** Reports pointer hover and keyboard focus, so the city can lift this project's tower. */
  onLinkedChange?: (linked: boolean) => void;
};

export const ProjectCard = ({
  project,
  projects,
  isShared,
  description,
  repositoryLinks,
  canOpen = true,
  linked = false,
  onLinkedChange,
  showBuilding = false,
}: ProjectCardProps) => {
  // The card's own building: the same tower the city draws for this project.
  const group = useMemo(
    () =>
      ({
        tenantGroupId: project.tenantGroupId,
        projects,
        isShared,
        nonSharedProject: [],
      }) as unknown as IProjectGroup,
    [project.tenantGroupId, projects, isShared],
  );
  const lastUpdated = projects.reduce((latest, environment) => {
    const timestamp = Date.parse(environment.lastUpdatedDate);
    return Number.isFinite(timestamp) ? Math.max(latest, timestamp) : latest;
  }, 0);
  const lastUpdatedLabel = lastUpdated
    ? formatDistanceToNowStrict(lastUpdated, { addSuffix: true })
    : consoleText("NOT_UPDATED_YET");
  return (
    <Card
      data-project-card={project.tenantGroupId}
      onPointerEnter={() => onLinkedChange?.(true)}
      onPointerLeave={() => onLinkedChange?.(false)}
      onFocus={() => onLinkedChange?.(true)}
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget as Node | null))
          onLinkedChange?.(false);
      }}
      className={cn(
        "group relative flex h-full min-w-0 flex-col rounded-sm bg-card p-0 shadow-surface-ring transition-shadow duration-200 hover:shadow-raised",
        linked && "shadow-raised ring-2 ring-primary/35",
      )}
    >
      <div className="flex items-start gap-3 px-4 pt-4">
        {showBuilding ? (
          <MiniTower group={group} lifted={linked} className="-mt-1" />
        ) : (
          <Folder3D
            environments={projects.map((environment) => environment.environment)}
            className="-mt-1"
          />
        )}
        <div className="min-w-0 flex-1">
          <CardTitle
            role="heading"
            aria-level={2}
            title={project.name}
            className="line-clamp-2 break-words text-base font-semibold leading-5 text-high-emphasis"
          >
            {project.name}
          </CardTitle>
          <p
            title={description?.trim() || undefined}
            className="mt-1 line-clamp-2 break-words text-xs leading-4 text-muted-foreground"
          >
            {description?.trim() || consoleText("NO_DESCRIPTION")}
          </p>
        </div>
        <ProjectActionButton project={project} isShared={isShared} canOpen={canOpen} />
      </div>

      {/* The building's floors: the first as a tag, the rest one click away in the dropdown. */}
      {/* The label and count, then one line: the environment tags, and opposite them, access. */}
      <dl className="px-4 pb-4 pt-3.5">
        <div className="flex h-4 items-center gap-1.5">
          <dt className="text-[11px] font-semibold uppercase tracking-[0.06em] text-muted-foreground">
            {consoleText("ENVIRONMENTS")}
          </dt>
          <dd className="rounded-[4px] bg-surface-warm px-1 text-[10px] font-semibold leading-4 tabular-nums text-high-emphasis">
            {projects.length}
          </dd>
        </div>
        <div className="mt-1.5 flex h-6 min-w-0 items-center justify-between gap-3">
          <dd className="flex min-w-0 items-center">
            <ProjectEnvironments projects={projects} compactOverflow inlineLimit={1} preventWrap />
          </dd>
          <dt className="sr-only">{consoleText("ACCESS")}</dt>
          <dd className="flex shrink-0 items-center">
            <ProjectAccessBadge isShared={isShared} />
          </dd>
        </div>
      </dl>

      <dl className="mt-auto flex min-w-0 items-center gap-3 border-t border-border/60 px-4 py-2">
        <div className="min-w-0 flex-1">
          <dt className="sr-only">{consoleText("REPOSITORIES")}</dt>
          <dd className="flex h-6 min-w-0 items-center gap-1.5 text-xs font-medium text-high-emphasis">
            <GitBranch className="h-3.5 w-3.5 shrink-0 text-muted-foreground" aria-hidden="true" />
            <ProjectRepositories repositoryLinks={repositoryLinks} />
          </dd>
        </div>
        <div className="shrink-0">
          <dt className="sr-only">{consoleText("UPDATED")}</dt>
          <dd
            className="flex h-6 items-center gap-1 text-[11px] text-muted-foreground"
            title={consoleText("UPDATED_TIME", { time: lastUpdatedLabel })}
          >
            <Clock3 className="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
            <span className="whitespace-nowrap">{lastUpdatedLabel}</span>
          </dd>
        </div>
      </dl>
    </Card>
  );
};
