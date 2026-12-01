import { projectText } from "@/layouts/project-overview/project-text";
import { ExternalLink } from "lucide-react";
import { Badge } from "@/layouts/project-overview/project-badge";
import { Card, CardContent } from "@/layouts/project-overview/project-card";
import { SectionHeading } from "@/components/section-heading/section-heading";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/layouts/project-overview/project-table";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { CopyToClipboardButton } from "@/components/copy-to-clipboard-button";
import { MaskedText } from "@/components/masked-text";
import { environmentOptions } from "@/constants/environment-options";
import { formatDate } from "@/lib/utils";
import { IProject } from "@/models/project.model";
import { useGetEnvRepositories } from "@/hooks/use-project";

const DEFAULT_LAST_DEPLOYMENT = "0001-01-01T00:00:00";

// Environments are listed in the same order the "Select environments" step
// offers them (dev → test → stg → … → prod); anything unrecognized sinks to
// the bottom of the list.
export const getEnvironmentOrder = (environment: string): number =>
  environmentOptions.find((option) => option.value === environment)?.index ??
  Number.MAX_SAFE_INTEGER;

const getEnvironmentLabel = (environment: string): string =>
  environmentOptions.find((option) => option.value === environment)?.label || environment || "-";

const isDeployed = (lastDeploymentDate?: string) =>
  !!lastDeploymentDate && lastDeploymentDate !== DEFAULT_LAST_DEPLOYMENT;

const EnvironmentBadge = ({ environment }: { environment: string }) => (
  <Badge
    variant="secondary"
    className={
      environment === "prod"
        ? "w-fit bg-primary/10 text-xs text-primary hover:bg-primary/10"
        : "w-fit text-xs"
    }
  >
    {getEnvironmentLabel(environment)}
  </Badge>
);

const EnvironmentDomain = ({
  project,
  hasDeployment,
}: {
  project: IProject;
  hasDeployment: boolean;
}) => {
  const [primary, ...rest] = project.applications ?? [];
  if (!primary) return <span className="text-muted-foreground">-</span>;
  return (
    <div className="flex items-center gap-2">
      {hasDeployment ? (
        <a
          href={primary.domain}
          target="_blank"
          rel="noreferrer"
          className="flex max-w-[220px] items-center gap-1 truncate text-primary hover:underline"
        >
          <span className="truncate">{primary.domain.replace(/^https?:\/\//, "")}</span>
          <ExternalLink className="h-3.5 w-3.5 shrink-0" />
        </a>
      ) : (
        <span
          className="flex max-w-[220px] items-center gap-2 truncate text-muted-foreground"
          title={projectText("UI_NO_REPOSITORY_HAS_BEEN_DEPLOYED_FOR_THIS_ENVIRONMENT_YET")}
        >
          <span className="truncate">{primary.domain.replace(/^https?:\/\//, "")}</span>
          <Badge variant="outline" className="w-fit shrink-0 text-[10px]">
            {projectText("UI_NOT_DEPLOYED")}
          </Badge>
        </span>
      )}
      {rest.length > 0 && (
        <Badge variant="secondary" className="w-fit text-xs">
          +{rest.length}
        </Badge>
      )}
    </div>
  );
};

const COLUMN_COUNT = 4;

const EnvironmentsTableLoading = () => (
  <>
    {Array.from({ length: 3 }).map((_, rowIndex) => (
      <TableRow key={rowIndex}>
        {Array.from({ length: COLUMN_COUNT }).map((_, cellIndex) => (
          <TableCell key={cellIndex}>
            <Skeleton className="h-6 w-full rounded-sm" />
          </TableCell>
        ))}
      </TableRow>
    ))}
  </>
);

type EnvironmentsCardProps = {
  environments: IProject[];
  isLoading?: boolean;
};

export const EnvironmentsCard = ({ environments, isLoading = false }: EnvironmentsCardProps) => {
  const firstTenantId = environments[0]?.tenantId || "";
  const {
    data: envRepositories,
    isLoading: isLoadingRepos,
    isFetching: isFetchingRepos,
  } = useGetEnvRepositories(firstTenantId);

  const isRepoDataLoading = isLoadingRepos || isFetchingRepos;
  const hasAnyDeployment = !!envRepositories?.data?.some((repo) =>
    isDeployed(repo.lastDeploymentDate),
  );

  const showRowLoading = isLoading || (isRepoDataLoading && !envRepositories?.data);

  return (
    <section className="space-y-3">
      <SectionHeading
        title={projectText("UI_ENVIRONMENTS")}
        description={projectText(
          "UI_ENVIRONMENTS_PROVISIONED_FOR_THIS_PROJECT_AND_THEIR_PUBLIC_DOMAINS",
        )}
      />
      <Card className="overflow-hidden p-0">
        <CardContent className="[&_[data-table-container]]:rounded-none [&_[data-table-container]]:shadow-none">
          <Table aria-label={projectText("UI_PROJECT_ENVIRONMENTS")} className="min-w-[760px]">
            <TableHeader>
              <TableRow className="hover:bg-transparent">
                <TableHead>{projectText("UI_ENVIRONMENT")}</TableHead>
                <TableHead>{projectText("UI_X_BLOCKS_KEY")}</TableHead>
                <TableHead>{projectText("UI_DOMAIN")}</TableHead>
                <TableHead>{projectText("UI_CREATED_ON")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {showRowLoading ? (
                <EnvironmentsTableLoading />
              ) : environments.length === 0 ? (
                <TableRow>
                  <TableCell
                    colSpan={COLUMN_COUNT}
                    className="h-24 text-center text-sm text-muted-foreground"
                  >
                    {projectText("UI_NO_ENVIRONMENTS_FOUND_FOR_THIS_PROJECT")}
                  </TableCell>
                </TableRow>
              ) : (
                environments.map((environment) => (
                  <TableRow key={environment.itemId} className="text-sm">
                    <TableCell>
                      <EnvironmentBadge environment={environment.environment} />
                    </TableCell>
                    <TableCell>
                      <div className="flex h-6 items-center gap-2 font-mono text-medium-emphasis">
                        <CopyToClipboardButton textToCopy={environment.tenantId}>
                          <MaskedText
                            text={environment.tenantId}
                            showFirstN={3}
                            showLastN={3}
                            length={20}
                          />
                        </CopyToClipboardButton>
                      </div>
                    </TableCell>
                    <TableCell>
                      <EnvironmentDomain project={environment} hasDeployment={hasAnyDeployment} />
                    </TableCell>
                    <TableCell className="whitespace-nowrap text-medium-emphasis">
                      {environment.createdDate
                        ? formatDate(new Date(environment.createdDate))
                        : "-"}
                    </TableCell>
                  </TableRow>
                ))
              )}
            </TableBody>
          </Table>
        </CardContent>
      </Card>
    </section>
  );
};
