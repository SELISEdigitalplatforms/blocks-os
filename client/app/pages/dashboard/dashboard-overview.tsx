import "@/pages/console/console.css";
import "@/layouts/project-overview/project.css";
import "./dashboard.css";
import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import { useEffect, useMemo, type ReactNode } from "react";
import { useGetEnvRepositories, useGetProject } from "@/hooks/use-project";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { DomainsSection } from "./components/domain";
import {
  DashboardTableSection,
  DashboardTableSkeleton,
} from "./components/dashboard-table-section";
import {
  ProjectActions,
  ProjectActionsSkeleton,
  ProjectOverview,
  ProjectOverviewSkeleton,
  ProjectRepoList,
} from "./components/project";
import { ProjectMetadata, ProjectMetadataSkeleton } from "./components/project/metadata";
import { AttentionCard } from "./components/overview/attention-card";
import { GlanceCard } from "./components/overview/glance-card";
import { OverviewSection } from "./components/overview/overview-section";
import {
  OVERVIEW_ANCHORS,
  getAttentionItems,
  getGlanceStats,
} from "./components/overview/overview-signals";

/**
 * The project Overview, in the console's design (`/app/console`): a greeting header,
 * "Needs attention", then the project's domains and repositories with "At a glance" and its details alongside, each
 * an uppercase section heading over a glass card.
 */
export const DashboardOverview = () => {
  const { t, language } = useDashboardTranslations();
  const { data, isFetching, isError } = useGetProject();
  const project = data?.data;
  const repositoriesQuery = useGetEnvRepositories(project?.tenantId || "");
  useEffect(() => {
    document.documentElement.lang = language;
  }, [language]);

  const domains = useMemo(() => project?.applications ?? [], [project?.applications]);
  // `undefined` until the list arrives, so the cards don't report "no repositories" early.
  const { isSuccess: repositoriesLoaded, data: repositoriesResponse } = repositoriesQuery;
  const repositories = useMemo(
    () => (repositoriesLoaded ? (repositoriesResponse?.data ?? []) : undefined),
    [repositoriesLoaded, repositoriesResponse],
  );
  const attention = useMemo(
    () => getAttentionItems({ isDisabled: !!project?.isDisabled, domains, repositories }),
    [project?.isDisabled, domains, repositories],
  );
  const stats = useMemo(() => getGlanceStats(domains, repositories), [domains, repositories]);

  // A failed load has nothing to stand in for, so it renders nothing, as before.
  if (!project) return isError ? null : <DashboardOverviewSkeleton />;

  return (
    <OverviewFrame>
      <header className="flex flex-wrap items-end justify-between gap-4">
        <ProjectOverview
          name={project.name || ""}
          tenantId={project.tenantId || ""}
          isFetching={isFetching}
          eyebrow={
            <span className="inline-flex items-center gap-2 text-[15px] leading-6">
              <span className="font-semibold text-high-emphasis">
                {t("CONSOLE.PROJECT_OVERVIEW")}
              </span>
            </span>
          }
        />
        <ProjectActions
          itemId={project.itemId || ""}
          isDisabled={!!project.isDisabled}
          createdBy={project.createdBy || ""}
          isFetching={isFetching}
        />
      </header>

      <div className="flex flex-wrap items-start gap-x-6 gap-y-10">
        <div className="flex min-w-0 flex-[999_1_560px] flex-col gap-10">
          <AttentionCard items={attention} />
          {/* Keyed on the project: both sections hold a page index, and switching
              projects must not land the reader on page 2 of a project they just left. */}
          <JumpTarget id={OVERVIEW_ANCHORS.domains}>
            <DomainsSection key={`domains-${project.tenantId}`} applications={domains} />
          </JumpTarget>
          <JumpTarget id={OVERVIEW_ANCHORS.repositories}>
            <ProjectRepoList
              key={`repos-${project.tenantId}`}
              project={project}
              isLoading={isFetching}
            />
          </JumpTarget>
        </div>
        <aside className="flex min-w-0 flex-[1_1_300px] flex-col gap-10">
          <GlanceCard stats={stats} />
          <DetailsCard title={t("CONSOLE.PROJECT_DETAILS")}>
            <ProjectMetadata
              environment={project.environment}
              createdBy={project.createdBy}
              createdDate={project.createdDate}
              lastUpdatedDate={project.lastUpdatedDate}
            />
          </DetailsCard>
        </aside>
      </div>
    </OverviewFrame>
  );
};

/** The console's column (`/app/console`), 1280px with its gutters and section gaps, on the
 *  dotted notebook paper; the sections' cards are glass (`.frost-scope`, globals.css). */
function OverviewFrame({
  children,
  ...props
}: { children: ReactNode } & React.ComponentProps<"main">) {
  return (
    <main
      className="os-console os-dashboard frost-backdrop frost-scope flex min-h-full flex-1 flex-col"
      {...props}
    >
      <div className="mx-auto flex w-full max-w-[1280px] flex-1 flex-col gap-6 px-5 pb-8 pt-5 sm:px-8 lg:pb-10 lg:pt-6">
        {children}
      </div>
    </main>
  );
}

/** A section the attention and glance cards can scroll to and focus. */
function JumpTarget({ id, children }: { id: string; children: ReactNode }) {
  return (
    <div id={id} tabIndex={-1} className="scroll-mt-6 rounded-sm focus:outline-none">
      {children}
    </div>
  );
}

function DetailsCard({ title, children }: { title: string; children: ReactNode }) {
  return (
    <OverviewSection title={title}>
      <div className="px-4 py-1">{children}</div>
    </OverviewSection>
  );
}

/**
 * The page's own layout with placeholders in place of the project, so the first load
 * doesn't flash a blank page and nothing jumps when it arrives.
 */
const DashboardOverviewSkeleton = () => {
  const { t } = useDashboardTranslations();
  return (
    <OverviewFrame aria-busy="true" aria-label={t("CONSOLE.LOADING_PROJECT")}>
      <header className="flex flex-wrap items-end justify-between gap-4">
        <ProjectOverviewSkeleton />
        <ProjectActionsSkeleton />
      </header>
      <div className="flex flex-wrap items-start gap-x-6 gap-y-10">
        <div className="flex min-w-0 flex-[999_1_560px] flex-col gap-10">
          <div className="space-y-3">
            <Skeleton className="h-4 w-40" />
            <div className="space-y-3 rounded-sm bg-card p-4 shadow-surface-ring">
              <Skeleton className="h-10 w-full" />
            </div>
          </div>
          <DashboardTableSection
            title={t("DOMAIN_SECTION.DOMAINS")}
            description={t("CONSOLE.DOMAINS_DESCRIPTION")}
          >
            <DashboardTableSkeleton label={t("CONSOLE.LOADING_DOMAINS")} rows={3} />
          </DashboardTableSection>
          <DashboardTableSection
            title={t("REPO_LIST.REPOSITORIES")}
            description={t("REPO_LIST.REPOSITORIES_DEPLOYED_FOR_THIS")}
          >
            <DashboardTableSkeleton label={t("CONSOLE.LOADING_REPOSITORIES")} />
          </DashboardTableSection>
        </div>
        <aside className="flex min-w-0 flex-[1_1_300px] flex-col gap-10">
          <div className="space-y-3">
            <Skeleton className="h-4 w-28" />
            <div className="space-y-3 rounded-sm bg-card p-4 shadow-surface-ring">
              <Skeleton className="h-10 w-full" />
              <Skeleton className="h-10 w-full" />
            </div>
          </div>
          <DetailsCard title={t("CONSOLE.PROJECT_DETAILS")}>
            <ProjectMetadataSkeleton />
          </DetailsCard>
        </aside>
      </div>
    </OverviewFrame>
  );
};
