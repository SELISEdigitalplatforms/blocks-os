import { consoleText } from "@/pages/console/console-text";
import { Card, CardTitle } from "@/pages/console/console-card";
import { Table, TableBody, TableCell, TableRow } from "@/components/ui-kits/table/table";
import { useIsMobile } from "@seliseblocks/genesis-os/hooks";
import type { IProjectGroup } from "@/pages/console/console-models";
import { formatDistanceToNow } from "date-fns";
import { cn } from "@/lib/utils";
import { Folder3D } from "@/pages/console/folder-3d";
import { MiniTower } from "./city/mini-tower";
import { ProjectAccessBadge } from "./project-access-badge";
import { ProjectActionButton } from "./project-action-button";
import { ProjectEnvironments } from "./project-environments";
import { ProjectRepositories } from "./project-repositories";
import { canOpenProject, getLatestProjectUpdate, getProjectGroupName } from "./project-list-utils";

type ProjectListProps = {
  projectGroups: IProjectGroup[];
  /** The project lifted in the console's city; its row highlights to match. */
  activeProjectId?: string | null;
  /** Reports row hover, so the city can lift that project's tower. */
  onActiveProjectChange?: (tenantGroupId: string | null) => void;
  /** Rows show the project's building only while the workspace city is up; otherwise its folder. */
  showBuilding?: boolean;
};

/** The row's leading icon: the city building in city mode, the folder otherwise. */
const ProjectIcon = ({
  group,
  showBuilding,
  lifted,
  className,
}: {
  group: IProjectGroup;
  showBuilding?: boolean;
  lifted: boolean;
  className?: string;
}) =>
  showBuilding ? (
    <MiniTower size="sm" group={group} lifted={lifted} className={className} />
  ) : (
    <Folder3D
      size="sm"
      environments={group.projects.map((environment) => environment.environment)}
      className={className}
    />
  );

const getLastUpdatedLabel = (group: IProjectGroup) => {
  const timestamp = getLatestProjectUpdate(group);
  return timestamp === 0
    ? consoleText("UNKNOWN")
    : formatDistanceToNow(timestamp, { addSuffix: true });
};

const ProjectMobileList = ({
  projectGroups,
  activeProjectId,
  onActiveProjectChange,
  showBuilding,
}: ProjectListProps) => (
  <div className="grid gap-3" data-testid="project-list-mobile">
    {projectGroups.map((group) => {
      const project = group.projects[0];

      return (
        <Card
          key={group.tenantGroupId}
          data-testid="project-list-row"
          onPointerEnter={() => onActiveProjectChange?.(group.tenantGroupId)}
          onPointerLeave={() => onActiveProjectChange?.(null)}
          className={cn(
            "group space-y-3 rounded-sm bg-card p-4 shadow-surface-ring",
            activeProjectId === group.tenantGroupId && "ring-2 ring-primary/35",
          )}
        >
          <div className="flex items-start gap-3">
            <ProjectIcon
              group={group}
              showBuilding={showBuilding}
              lifted={activeProjectId === group.tenantGroupId}
            />
            <div className="min-w-0 flex-1 space-y-1">
              <CardTitle className="break-words text-base font-semibold text-high-emphasis">
                {getProjectGroupName(group) || consoleText("UNNAMED_PROJECT")}
              </CardTitle>
              <p className="line-clamp-2 text-xs italic leading-relaxed text-muted-foreground">
                {group.description?.trim() || consoleText("NO_DESCRIPTION")}
              </p>
              <ProjectAccessBadge isShared={group.isShared} />
            </div>
            {project && (
              <ProjectActionButton
                project={project}
                isShared={group.isShared}
                canOpen={canOpenProject(group)}
              />
            )}
          </div>
          <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
            <ProjectEnvironments projects={group.projects} />
            <p className="text-xs text-muted-foreground">
              {consoleText("UPDATED_TIME", { time: getLastUpdatedLabel(group) })}
            </p>
          </div>
          <div className="border-t border-border/60 pt-3">
            <ProjectRepositories repositoryLinks={group.repositoryLinks} />
          </div>
        </Card>
      );
    })}
  </div>
);

export const ProjectList = ({
  projectGroups,
  activeProjectId,
  onActiveProjectChange,
  showBuilding,
}: ProjectListProps) => {
  const isMobile = useIsMobile();

  if (isMobile) {
    return (
      <ProjectMobileList
        projectGroups={projectGroups}
        activeProjectId={activeProjectId}
        onActiveProjectChange={onActiveProjectChange}
        showBuilding={showBuilding}
      />
    );
  }

  return (
    <Table
      data-table
      aria-label={consoleText("PROJECT_LIST")}
      data-testid="project-list-table"
      // Each row is its own outlined card with a gap between: see `row-cards` in globals.css.
      data-layout="row-cards"
      className="min-w-[640px] bg-transparent"
    >
      <TableBody>
        {projectGroups.map((group) => {
          const project = group.projects[0];

          return (
            <TableRow
              key={group.tenantGroupId}
              data-testid="project-list-row"
              onPointerEnter={() => onActiveProjectChange?.(group.tenantGroupId)}
              onPointerLeave={() => onActiveProjectChange?.(null)}
              data-linked={activeProjectId === group.tenantGroupId ? "true" : undefined}
              className="group data-[linked=true]:[&>td]:bg-primary/[0.05]"
            >
              <TableCell className="max-w-64 break-words py-4 pl-5 font-medium text-high-emphasis">
                <div className="flex items-start gap-2.5">
                  <ProjectIcon
                    group={group}
                    showBuilding={showBuilding}
                    className="-mt-1"
                    lifted={activeProjectId === group.tenantGroupId}
                  />
                  <div className="min-w-0 flex-1 space-y-1">
                    <span className="block break-words">
                      {getProjectGroupName(group) || consoleText("UNNAMED_PROJECT")}
                    </span>
                    <p className="line-clamp-2 text-xs italic font-normal leading-relaxed text-muted-foreground">
                      {group.description?.trim() || consoleText("NO_DESCRIPTION")}
                    </p>
                  </div>
                </div>
              </TableCell>
              <TableCell className="py-4">
                <div className="mt-1 flex flex-col gap-1">
                  <ProjectEnvironments projects={group.projects} />
                  <ProjectRepositories repositoryLinks={group.repositoryLinks} />
                </div>
              </TableCell>
              <TableCell className="py-4">
                <ProjectAccessBadge isShared={group.isShared} />
              </TableCell>
              <TableCell className="whitespace-nowrap py-4 text-muted-foreground">
                {consoleText("UPDATED_TIME", { time: getLastUpdatedLabel(group) })}
              </TableCell>
              <TableCell className="py-4 pr-5 text-right">
                {project && (
                  <ProjectActionButton
                    project={project}
                    isShared={group.isShared}
                    canOpen={canOpenProject(group)}
                  />
                )}
              </TableCell>
            </TableRow>
          );
        })}
      </TableBody>
    </Table>
  );
};
