import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import { DashboardTableSection, DashboardTableSkeleton } from "../dashboard-table-section";
import { useGetEnvRepositories } from "@/hooks/use-project";
import type { IProject } from "@/models/project.model";
import { useState } from "react";
import { ProjectRepoTable } from "./repo-table";

export const ProjectRepoList = ({
  project,
  isLoading,
}: {
  project: IProject;
  isLoading: boolean;
}) => {
  const { t } = useDashboardTranslations();
  const { applications } = project;
  // Held here rather than in the table: the skeleton branch below unmounts the table on
  // every background refetch, which would silently return a reader to the first page.
  const [repoPageIndex, setRepoPageIndex] = useState(0);
  const [repoSearch, setRepoSearch] = useState("");
  const handleRepoSearchChange = (value: string) => {
    setRepoPageIndex(0);
    setRepoSearch(value);
  };
  const {
    data: envRepositoriesResponse,
    isLoading: isLoadingEnvRepos,
    isFetching: isFetchingEnvRepos,
  } = useGetEnvRepositories(project?.tenantId || "");

  return (
    <>
      {isLoading || isLoadingEnvRepos || isFetchingEnvRepos ? (
        <DashboardTableSection
          title={t("REPO_LIST.REPOSITORIES")}
          description={t("REPO_LIST.REPOSITORIES_DEPLOYED_FOR_THIS")}
        >
          <DashboardTableSkeleton label={t("CONSOLE.LOADING_REPOSITORIES")} />
        </DashboardTableSection>
      ) : (
        <ProjectRepoTable
          data={envRepositoriesResponse?.data ?? []}
          domains={applications}
          projectKey={project?.tenantId || ""}
          projectEnv={project?.environment || ""}
          page={repoPageIndex}
          onPageChange={setRepoPageIndex}
          search={repoSearch}
          onSearchChange={handleRepoSearchChange}
        />
      )}
    </>
  );
};
