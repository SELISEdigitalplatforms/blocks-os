import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { DashboardSectionCard } from "@seliseblocks/genesis-os/components";
import { useGetEnvRepositories } from "@/hooks/use-project";
import type { IEnvRepository, IProject } from "@/models/project.model";
import { useState } from "react";
import { SetCustomDomainDialog } from "../custom-domain/dialog";
import { ProjectRepoTable } from "./repo-table";
import { useT } from "@seliseblocks/genesis-os";

export const ProjectRepoList = ({
  project,
  isLoading,
}: {
  project: IProject;
  isLoading: boolean;
}) => {
  const { t } = useT("os.dashboard");
  const { applications } = project;
  // Held here rather than in the table: the skeleton branch below unmounts the table on
  // every background refetch, which would silently return a reader to the first page.
  const [repoPageIndex, setRepoPageIndex] = useState(0);
  const [repoSearch, setRepoSearch] = useState("");
  const handleRepoSearchChange = (value: string) => {
    setRepoPageIndex(0);
    setRepoSearch(value);
  };
  // The Custom domains dialog is held here too, outside the skeleton branch: a save's background
  // refetch would otherwise unmount it and lose a refusal's row errors (D6).
  const [customDomainsTarget, setCustomDomainsTarget] = useState<IEnvRepository | null>(null);
  const {
    data: envRepositoriesResponse,
    isLoading: isLoadingEnvRepos,
    isFetching: isFetchingEnvRepos,
  } = useGetEnvRepositories(project?.tenantId || "");

  const isRefreshing = isLoading || isLoadingEnvRepos || isFetchingEnvRepos;

  return (
    // The "Go to Repositories" target of the Domains section's "Can't delete this domain" dialog,
    // present in both branches so a refetch never removes it.
    <section id="repositories">
      {/* One instance, target swaps per row */}
      <SetCustomDomainDialog
        open={customDomainsTarget !== null}
        onOpenChange={(open) => {
          if (!open) setCustomDomainsTarget(null);
        }}
        repo={customDomainsTarget}
        domains={applications}
        projectKey={project?.tenantId || ""}
        projectEnv={project?.environment || ""}
      />
      {isRefreshing ? (
        <div className="mt-6 rounded-lg border bg-card px-2 py-2 shadow-xs md:mt-0">
          <div className="grid-col-1 grid gap-3 px-2 py-4 md:grid-cols-2 md:gap-4 lg:gap-6">
            {Array.from({ length: 6 }).map((_item, index) => (
              <div key={index}>
                <Skeleton className="h-5 w-1/2" />
                <Skeleton className="mt-2 h-5 w-full" />
              </div>
            ))}
          </div>
        </div>
      ) : (
        <DashboardSectionCard
          title={t("REPO_LIST.REPOSITORIES")}
          description={t("REPO_LIST.REPOSITORIES_DEPLOYED_FOR_THIS")}
          contentClassName="p-0"
        >
          <ProjectRepoTable
            data={envRepositoriesResponse?.data ?? []}
            onEditCustomDomains={setCustomDomainsTarget}
            page={repoPageIndex}
            onPageChange={setRepoPageIndex}
            search={repoSearch}
            onSearchChange={handleRepoSearchChange}
          />
        </DashboardSectionCard>
      )}
    </section>
  );
};
