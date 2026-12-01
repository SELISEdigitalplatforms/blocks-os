import type { ReactNode } from "react";
import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { MaskedText } from "@seliseblocks/genesis-os/components";
import { CopyButton } from "../onboard/copy-button";

type ProjectOverviewProps = {
  name: string;
  tenantId: string;
  /** Kept for existing callers; the branch is displayed in project details. */
  environment?: string;
  isFetching?: boolean;
  /** A quiet line above the title (the Overview board's greeting). */
  eyebrow?: ReactNode;
  /** One sentence on the project's state, led by a status dot. */
  summary?: ReactNode;
};

/**
 * The page header's identity block, styled as the console's (`/app/console`): an eyebrow,
 * the project's name, then one line with the state summary and the project key.
 */
export const ProjectOverview: React.FC<ProjectOverviewProps> = ({
  name,
  tenantId,
  isFetching = false,
  eyebrow,
  summary,
}) => {
  const { t } = useDashboardTranslations();
  if (isFetching) {
    return <ProjectOverviewSkeleton />;
  }
  return (
    <div className="flex min-w-0 max-w-full flex-col items-start">
      {eyebrow && <p className="mb-1 text-[13px] font-medium text-muted-foreground">{eyebrow}</p>}
      <h1 className="min-w-0 break-words text-3xl font-semibold tracking-tight text-high-emphasis sm:text-[2.25rem]">
        {name}
      </h1>
      <div className="mt-3 flex max-w-full flex-wrap items-center gap-x-3.5 gap-y-1">
        {summary && <div className="text-sm text-medium-emphasis">{summary}</div>}
        <div className="flex items-center gap-x-1.5 font-mono text-xs text-muted-foreground">
          <span>{t("OVERVIEW.X_BLOCKS_KEY")}</span>
          <MaskedText text={tenantId || ""} showFirstN={3} showLastN={3} length={14} />
          <CopyButton
            text={tenantId || ""}
            label={t("CONSOLE.COPY_PROJECT_KEY")}
            className="h-6 w-6 rounded-sm text-muted-foreground hover:text-primary"
          />
        </div>
      </div>
    </div>
  );
};

export const ProjectOverviewSkeleton = () => {
  const { t } = useDashboardTranslations();
  return (
    <div className="flex max-w-full flex-col items-start">
      <Skeleton className="mb-1.5 h-3.5 w-32" />
      <Skeleton className="h-9 w-64" />
      <div className="mt-2 flex flex-wrap items-center gap-1.5">
        <p className="font-mono text-xs text-muted-foreground">{t("OVERVIEW.X_BLOCKS_KEY")}</p>
        <Skeleton className="h-4 w-28" />
      </div>
    </div>
  );
};
