import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { PAGE_SIZE_OPTIONS, Pagination } from "@/modules/logic/components/ui-kits/pagination/pagination";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { Segmented } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { STEP_KEYS } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { RollbackDialog } from "@/modules/logic/function-app/components/restore-dialogs/restore-dialogs";
import { useBuilds, useDeployPage } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useCommit } from "@/modules/logic/function-app/hooks/use-workspace";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";
import { canRollBackTo, deployLabel, durationOf, failedStepOf, type DeployLabel } from "@/modules/logic/function-app/utils/deploy-history";
import { formatDuration, formatRelativeTime } from "@/modules/logic/functions/utils/format";

type Filter = "all" | "live" | "failed" | "replaced";

export const LABEL_KEYS: Record<DeployLabel, string> = {
  running: "DEPLOYS.RUNNING",
  live: "DEPLOYS.LIVE",
  failed: "DEPLOYS.FAILED",
  replaced: "DEPLOYS.REPLACED",
  cancelled: "DEPLOYS.CANCELLED",
  rollback: "DEPLOYS.ROLLBACK",
};

const LABEL_VARIANT: Record<DeployLabel, "success" | "error" | "secondary" | "info" | "warning"> = {
  running: "info",
  live: "success",
  failed: "error",
  replaced: "secondary",
  cancelled: "secondary",
  rollback: "warning",
};

export const DeployLabelBadge = ({ label }: { label: DeployLabel }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Badge variant={LABEL_VARIANT[label]} className="w-fit rounded-md">
      {t(LABEL_KEYS[label])}
    </Badge>
  );
};

const CommitMessage = ({ commitId }: { commitId: string | null }) => {
  const { data } = useCommit(commitId);
  return <span className="max-w-[320px] truncate text-sm">{data?.message ?? ""}</span>;
};

/** Every deploy of this workspace, newest first, with its outcome and the step a failed one stopped at. */
export const DeploysPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const [page, setPage] = useState(0);
  const [size, setSize] = useState(10);
  const [filter, setFilter] = useState<Filter>("all");
  const [search, setSearch] = useState("");
  const [rollingBack, setRollingBack] = useState(false);
  const { data: settings } = useFunctionAppSettings();
  const { data, isLoading, isError } = useDeployPage(page, size);
  const { data: builds } = useBuilds();
  const needle = search.trim().toLowerCase();
  const rows = (data?.items ?? []).filter((entry) => {
    const label = deployLabel(entry, settings);
    return (filter === "all" || label === filter) && (!needle || (entry.commitId ?? "").startsWith(needle) || entry.deployId.includes(needle));
  });

  const stepCell = (entry: IDeployEntry) => {
    const step = failedStepOf(builds?.items.find((build) => build.deployId === entry.deployId));
    return step ? t(STEP_KEYS[step]) : "—";
  };

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-6 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("DEPLOYS.TITLE")}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("DEPLOYS.SUBTITLE")}</p>
            <p className="mt-2 flex items-center gap-2 text-xs text-medium-emphasis">
              <span>{t("DEPLOYS.KEPT")}</span>
              {settings?.deployedCommitId && (
                <>
                  <span>{t("STATUS.LIVE")}</span>
                  <code className="font-mono font-semibold text-primary">{shortId(settings.deployedCommitId)}</code>
                </>
              )}
            </p>
          </div>
          <Button size="sm" variant="outline" asChild>
            <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("DETAIL.BACK")}</Link>
          </Button>
        </div>
        <Card>
          <CardHeader className="mb-2 flex flex-row flex-wrap items-center gap-3">
            <Segmented
              label={t("HISTORY.FILTER")}
              value={filter}
              onChange={setFilter}
              options={[
                { value: "all", label: t("RUNS.ALL") },
                { value: "live", label: t("DEPLOYS.LIVE") },
                { value: "failed", label: t("DEPLOYS.FAILED") },
                { value: "replaced", label: t("DEPLOYS.REPLACED") },
              ]}
            />
            <Input className="h-8 w-64" aria-label={t("DEPLOYS.SEARCH")} placeholder={t("DEPLOYS.SEARCH")} value={search} onChange={(event) => setSearch(event.target.value)} />
          </CardHeader>
          <CardContent className="flex flex-col gap-3">
            {isLoading && <Skeleton className="h-40 w-full" />}
            {isError && <p className="py-10 text-center text-sm text-medium-emphasis">{t("DEPLOYS.LOAD_FAILED")}</p>}
            {!isLoading && !isError && rows.length === 0 && <p className="py-10 text-center text-sm text-medium-emphasis">{t("DEPLOYS.EMPTY")}</p>}
            {rows.length > 0 && (
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>{t("RUNS.STATUS")}</TableHead>
                    <TableHead>{t("HISTORY.COMMIT")}</TableHead>
                    <TableHead>{t("DEPLOYS.STARTED_BY")}</TableHead>
                    <TableHead>{t("DEPLOYS.STARTED")}</TableHead>
                    <TableHead>{t("RUNS.DURATION")}</TableHead>
                    <TableHead>{t("DEPLOYS.FAILED_STEP")}</TableHead>
                    <TableHead>
                      <span className="sr-only">{t("TABLE.ROW_ACTIONS")}</span>
                    </TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {rows.map((entry) => (
                    <TableRow key={entry.deployId} className="cursor-pointer" onClick={() => navigate(scoped(FUNCTION_APP_ROUTES.DEPLOY(entry.deployId)))}>
                      <TableCell>
                        <DeployLabelBadge label={deployLabel(entry, settings)} />
                      </TableCell>
                      <TableCell>
                        <span className="flex items-center gap-2">
                          <code className="font-mono text-xs font-semibold text-primary">{shortId(entry.commitId) || "—"}</code>
                          <CommitMessage commitId={entry.commitId} />
                        </span>
                      </TableCell>
                      <TableCell className="text-sm text-medium-emphasis">{entry.requestedBy ?? "—"}</TableCell>
                      <TableCell className="text-sm text-medium-emphasis">{formatRelativeTime(entry.requestedAt)}</TableCell>
                      <TableCell className="text-sm">{formatDuration(durationOf(entry))}</TableCell>
                      <TableCell className="text-sm text-medium-emphasis">{stepCell(entry)}</TableCell>
                      <TableCell onClick={(event) => event.stopPropagation()}>
                        {canRollBackTo(entry, settings) && (
                          <Button size="sm" variant="outline" className="h-7" onClick={() => setRollingBack(true)}>
                            {t("DEPLOYS.ROLL_BACK_TO")}
                          </Button>
                        )}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
            {(data?.totalCount ?? 0) > 0 && (
              <div className="flex justify-end">
                <Pagination
                  totalCount={data?.totalCount ?? 0}
                  page={page}
                  pageSize={size}
                  pageSizeOptions={PAGE_SIZE_OPTIONS}
                  onChange={setPage}
                  onPageSizeChange={(next) => {
                    setSize(next);
                    setPage(0);
                  }}
                />
              </div>
            )}
          </CardContent>
        </Card>
      </section>
      {rollingBack && settings?.deployedCommitId && settings.previousCommitId && (
        <RollbackDialog liveCommit={settings.deployedCommitId} previousCommit={settings.previousCommitId} onClose={() => setRollingBack(false)} />
      )}
    </div>
  );
};
