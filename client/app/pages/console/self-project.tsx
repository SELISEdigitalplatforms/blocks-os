import { consoleText } from "@/pages/console/console-text";
import {
  ProjectCardLoadingSkeleton,
  ProjectListRowLoadingSkeleton,
} from "@/pages/console/project-skeleton";
import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/components/ui-kits/tooltip/tooltip";
import { useGetProjects } from "@seliseblocks/genesis-os/hooks";
import { getEnvironmentLabel } from "./project-list-utils";
import { motion, useReducedMotion } from "framer-motion";
import { Plus } from "lucide-react";
import { useState, type ReactNode } from "react";
import ConsoleCreateProject from "./console-create";
import { ProjectCity, ProjectCitySkeleton } from "./city/project-city";
import { ProjectCard } from "./project-card";
import { ProjectList } from "./project-list";
import {
  canOpenProject,
  countOwnedProjectGroups,
  MAX_OWNED_PROJECT_GROUPS,
} from "./project-list-utils";
import { ProjectToolbar } from "./project-toolbar";
import { useCreateProjectRedirect } from "./use-create-project-redirect";
import type { ProjectViewMode } from "./use-project-list-state";
import { useProjectListState } from "./use-project-list-state";

const cardVariants = {
  hidden: { opacity: 0, y: 8 },
  visible: (i: number) => ({
    opacity: 1,
    y: 0,
    transition: {
      delay: Math.min(i, 4) * 0.04,
      duration: 0.28,
      ease: [0.22, 0.61, 0.36, 1] as [number, number, number, number],
    },
  }),
};

const SelfProjectLoading = ({ viewMode }: { viewMode: ProjectViewMode }) => {
  if (viewMode === "list") {
    return (
      <div className="flex flex-col gap-2">
        {["sk-1", "sk-2", "sk-3", "sk-4", "sk-5"].map((itemKey) => (
          <ProjectListRowLoadingSkeleton key={itemKey} />
        ))}
      </div>
    );
  }

  return (
    <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
      {["sk-1", "sk-2", "sk-3", "sk-4", "sk-5", "sk-6"].map((itemKey) => (
        <ProjectCardLoadingSkeleton key={itemKey} />
      ))}
    </div>
  );
};

const CreateProjectButton = ({
  projectLimitReached = false,
}: {
  projectLimitReached?: boolean;
}) => {
  const { handleClick, isDisabled, isFetching } = useCreateProjectRedirect();

  const button = (
    <Button
      type="button"
      size="sm"
      className="h-9 w-9 gap-2 p-0 sm:w-auto sm:px-4"
      aria-label={consoleText("CREATE_PROJECT")}
      disabled={projectLimitReached || isDisabled || isFetching}
      onClick={handleClick}
    >
      <Plus className="h-4 w-4" />
      <span className="hidden sm:inline">{consoleText("CREATE_PROJECT")}</span>
    </Button>
  );

  if (!projectLimitReached) return button;

  return (
    <TooltipProvider>
      <Tooltip>
        <TooltipTrigger asChild>
          <span className="inline-flex cursor-not-allowed" tabIndex={0}>
            {button}
          </span>
        </TooltipTrigger>
        <TooltipContent side="bottom" className="max-w-64 text-center text-xs">
          {consoleText("PROJECT_LIMIT_MESSAGE")}
        </TooltipContent>
      </Tooltip>
    </TooltipProvider>
  );
};

export type SelfProjectProps = {
  /** The line above the page title, e.g. a greeting. Defaults to "Workspace console". */
  greeting?: ReactNode;
  canCreateProject?: boolean;
  environmentFilter?: string;
  onClearEnvironmentFilter?: () => void;
  /** Sets the console's environment filter; the city's chips use it. */
  onEnvironmentFilterChange?: (environment?: string) => void;
  /** Whether the workspace city is up. Hidden unless asked for. */
  showCity?: boolean;
  onHideCity?: () => void;
  onOpenCommands?: () => void;
};

export const SelfProject = ({
  greeting = consoleText("WORKSPACE_CONSOLE"),
  canCreateProject = false,
  environmentFilter,
  onClearEnvironmentFilter,
  onEnvironmentFilterChange,
  onOpenCommands,
  showCity = false,
  onHideCity,
}: SelfProjectProps) => {
  // The project lifted in the city and highlighted in the grid; either side can set it.
  const [activeProjectId, setActiveProjectId] = useState<string | null>(null);
  const reducedMotion = useReducedMotion();
  const { data, isLoading, isError, refetch } = useGetProjects({ enabled: true });
  const isPending = isLoading;
  const projectGroups = data || [];
  const { setViewMode, viewMode, visibleProjectGroups } = useProjectListState(
    projectGroups,
    environmentFilter,
  );

  const productionCount = projectGroups.filter((group) =>
    group.projects.some((project) =>
      ["prod", "production"].includes(project.environment.toLowerCase()),
    ),
  ).length;
  const sharedCount = projectGroups.filter((group) => group.isShared).length;
  const environmentCount = projectGroups.reduce((total, group) => total + group.projects.length, 0);
  const domainCount = projectGroups.reduce(
    (total, group) =>
      total +
      group.projects.reduce(
        (sum, environment) =>
          sum + (environment.isDisabled ? 0 : (environment.applications?.length ?? 0)),
        0,
      ),
    0,
  );
  const showProjectOverview = isPending || projectGroups.length > 0;
  const showWelcomeCard = !isPending && projectGroups.length === 0 && canCreateProject;
  // Shared groups don't count toward the owner's limit (upstream's rule, one definition).
  const hasReachedProjectLimit =
    !isPending &&
    canCreateProject &&
    countOwnedProjectGroups(projectGroups) >= MAX_OWNED_PROJECT_GROUPS;

  if (isError && !data) {
    return (
      <section
        className="rounded-sm bg-card px-6 py-12 text-center shadow-surface-ring"
        aria-labelledby="console-error-heading"
      >
        <h1 id="console-error-heading" className="text-xl font-semibold text-high-emphasis">
          {consoleText("PROJECTS_COULD_NOT_BE_LOADED")}
        </h1>
        <p className="mt-2 text-sm text-muted-foreground">
          {consoleText("TRY_AGAIN_TO_LOAD_YOUR_WORKSPACE")}
        </p>
        <Button
          type="button"
          variant="outline"
          size="sm"
          className="mt-5"
          onClick={() => void refetch()}
        >
          {consoleText("TRY_AGAIN")}
        </Button>
      </section>
    );
  }

  let projectsContent: ReactNode;
  if (isPending) {
    projectsContent = <SelfProjectLoading viewMode={viewMode} />;
  } else if (viewMode === "grid") {
    projectsContent = (
      <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        {visibleProjectGroups.map((project, index) => (
          <motion.div
            key={project.tenantGroupId}
            variants={cardVariants}
            custom={index}
            initial={reducedMotion ? false : "hidden"}
            animate="visible"
          >
            {project.projects[0] && (
              <ProjectCard
                project={project.projects[0]}
                projects={project.projects}
                isShared={project.isShared}
                description={project.description}
                repositoryLinks={project.repositoryLinks}
                canOpen={canOpenProject(project)}
                showBuilding={showCity}
                linked={showCity && activeProjectId === project.tenantGroupId}
                onLinkedChange={(linked) =>
                  setActiveProjectId((current) =>
                    linked
                      ? project.tenantGroupId
                      : current === project.tenantGroupId
                        ? null
                        : current,
                  )
                }
              />
            )}
          </motion.div>
        ))}
      </div>
    );
  } else {
    projectsContent = (
      <ProjectList
        projectGroups={visibleProjectGroups}
        activeProjectId={showCity ? activeProjectId : null}
        onActiveProjectChange={setActiveProjectId}
        showBuilding={showCity}
      />
    );
  }

  return (
    <section
      className="flex flex-col gap-6"
      aria-labelledby={showProjectOverview ? "console-projects-heading" : undefined}
      aria-label={showProjectOverview ? undefined : consoleText("PROJECTS")}
    >
      {showProjectOverview && (
        <div>
          <p className="mb-0.5 text-[13px] font-medium text-muted-foreground">{greeting}</p>
          <div>
            <div className="flex items-center justify-between gap-3">
              <h1
                id="console-projects-heading"
                className="text-2xl font-semibold text-high-emphasis"
              >
                {consoleText("YOUR_PROJECTS")}
              </h1>
            </div>
            <dl
              className="mt-1.5 flex flex-wrap items-baseline gap-x-5 gap-y-1"
              aria-label={consoleText("PROJECT_SUMMARY")}
            >
              {[
                {
                  get label() {
                    return consoleText("TOTAL_PROJECTS");
                  },
                  value: projectGroups.length,
                },
                {
                  get label() {
                    return consoleText("ENVIRONMENTS");
                  },
                  value: environmentCount,
                },
                {
                  get label() {
                    return consoleText("DOMAINS");
                  },
                  value: domainCount,
                },
                {
                  get label() {
                    return consoleText("PRODUCTION");
                  },
                  value: productionCount,
                },
                {
                  get label() {
                    return consoleText("SHARED");
                  },
                  value: sharedCount,
                },
              ].map(({ label, value }) => (
                <div key={label} className="flex items-baseline gap-1.5">
                  <dt className="order-1 text-[13px] text-muted-foreground">{label}</dt>
                  {isPending ? (
                    <dd className="order-2">
                      <Skeleton data-skeleton className="h-5 w-6 rounded-sm" />
                    </dd>
                  ) : (
                    <dd className="order-2 text-sm font-medium tabular-nums text-high-emphasis">
                      {value}
                    </dd>
                  )}
                </div>
              ))}
            </dl>
          </div>
        </div>
      )}

      {/* The workspace city: the hero of the console, above the cards it mirrors. */}
      {showCity && isPending && <ProjectCitySkeleton />}
      {showCity && !isPending && projectGroups.some((group) => group.projects.length > 0) && (
        <ProjectCity
          onHide={onHideCity}
          groups={projectGroups}
          activeProjectId={activeProjectId}
          onActiveProjectChange={setActiveProjectId}
          environmentFilter={environmentFilter}
          onEnvironmentFilterChange={onEnvironmentFilterChange}
        />
      )}

      <div className="flex flex-col gap-4">
        {!showWelcomeCard && (
          <ProjectToolbar
            actions={
              canCreateProject && isPending ? (
                <Skeleton data-skeleton className="h-9 w-9 rounded-sm sm:w-36" />
              ) : canCreateProject && projectGroups.length > 0 ? (
                <CreateProjectButton projectLimitReached={hasReachedProjectLimit} />
              ) : undefined
            }
            activeEnvironmentLabel={
              environmentFilter ? getEnvironmentLabel(environmentFilter) : undefined
            }
            onClearEnvironmentFilter={onClearEnvironmentFilter}
            onOpenCommands={onOpenCommands}
            onViewModeChange={setViewMode}
            showViewToggle={isPending || projectGroups.length > 0}
            viewMode={viewMode}
          />
        )}
        {projectsContent}
        {!isPending &&
          environmentFilter &&
          projectGroups.length > 0 &&
          visibleProjectGroups.length === 0 && (
            <div className="flex flex-col items-center gap-3 rounded-sm border border-dashed px-6 py-10 text-center">
              <p className="text-sm text-muted-foreground">
                {consoleText("NO_PROJECTS_FOR_ENVIRONMENT", {
                  label: getEnvironmentLabel(environmentFilter),
                })}
              </p>
              {onClearEnvironmentFilter && (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={onClearEnvironmentFilter}
                >
                  {consoleText("CLEAR_FILTER")}
                </Button>
              )}
            </div>
          )}
        {!isPending &&
          projectGroups.length === 0 &&
          (canCreateProject ? (
            <ConsoleCreateProject />
          ) : (
            <div className="flex flex-col items-center gap-3 rounded-sm bg-card px-6 py-12 text-center shadow-surface-ring">
              <h3 className="text-base font-semibold text-high-emphasis">
                {consoleText("NO_PROJECTS_YET")}
              </h3>
              <p className="max-w-sm text-sm text-muted-foreground">
                {consoleText("YOU_DON_T_HAVE_ACCESS_TO_ANY_PROJECTS_YET")}
              </p>
            </div>
          ))}
      </div>
    </section>
  );
};
