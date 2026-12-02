import { useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { Pagination } from "@/modules/logic/components/ui-kits/pagination/pagination";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { Segmented } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { RollbackDialog } from "@/modules/logic/function-app/components/restore-dialogs/restore-dialogs";
import { HistoryTable } from "@/modules/logic/function-app/components/history-table/history-table";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useHistory, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { presentFiles } from "@/modules/logic/function-app/utils/workspace";

const PAGE_SIZE = 20;
const ALL_FILES = "*";
type Filter = "all" | "deployed";

/** Every commit of the tenant workspace; filter by file, search, and open a commit to see what it changed. */
export const HistoryPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const [page, setPage] = useState(0);
  const [file, setFile] = useState(ALL_FILES);
  const [filter, setFilter] = useState<Filter>("all");
  const [search, setSearch] = useState("");
  const [isRollbackOpen, setIsRollbackOpen] = useState(false);
  const { data: settings } = useFunctionAppSettings();
  const { data: workspace } = useWorkspace();
  const { data, isLoading } = useHistory(page, PAGE_SIZE, file === ALL_FILES ? null : file);
  const deployed = settings?.deployedCommitId ?? null;
  const needle = search.trim().toLowerCase();
  const commits = (data?.items ?? []).filter(
    (commit) =>
      (filter === "all" || commit.id === deployed || commit.id === settings?.previousCommitId) &&
      (!needle || commit.message.toLowerCase().includes(needle) || commit.id.startsWith(needle)),
  );
  const paths = presentFiles(workspace)
    .map((item) => item.path)
    .sort((a, b) => a.localeCompare(b));

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-6 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("HISTORY.TITLE")}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("HISTORY.SUBTITLE")}</p>
            <p className="mt-2 flex items-center gap-2 text-xs text-medium-emphasis">
              <span>{t("HISTORY.COUNT", { count: data?.totalCount ?? 0 })}</span>
              {deployed && (
                <>
                  <span>·</span>
                  <span>{t("STATUS.LIVE")}</span>
                  <code className="font-mono font-semibold text-primary">{shortId(deployed)}</code>
                </>
              )}
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            {deployed && settings?.previousCommitId && (
              <Button size="sm" variant="outline" onClick={() => setIsRollbackOpen(true)}>
                {t("COMMIT_PAGE.ROLLBACK", { commit: shortId(settings.previousCommitId) })}
              </Button>
            )}
            <Button size="sm" variant="outline" asChild>
              <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("DETAIL.BACK")}</Link>
            </Button>
          </div>
        </div>
        <Card>
          <CardHeader className="mb-2 flex flex-row flex-wrap items-center gap-3">
            <Segmented
              label={t("HISTORY.FILTER")}
              value={filter}
              onChange={setFilter}
              options={[
                { value: "all", label: t("RUNS.ALL") },
                { value: "deployed", label: t("HISTORY.DEPLOYED") },
              ]}
            />
            <Input className="h-8 w-64" aria-label={t("HISTORY.SEARCH")} placeholder={t("HISTORY.SEARCH")} value={search} onChange={(event) => setSearch(event.target.value)} />
            <Select
              value={file}
              onValueChange={(value) => {
                setFile(value);
                setPage(0);
              }}
            >
              <SelectTrigger className="h-8 w-64" aria-label={t("HISTORY.FILE")}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL_FILES}>{t("HISTORY.ALL_FILES")}</SelectItem>
                {paths.map((path) => (
                  <SelectItem key={path} value={path}>
                    {path}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </CardHeader>
          <CardContent className="flex flex-col gap-3">
            <HistoryTable commits={commits} isLoading={isLoading} deployedCommitId={deployed} previousCommitId={settings?.previousCommitId} showFiles />
            {(data?.totalCount ?? 0) > PAGE_SIZE && (
              <div className="flex justify-end">
                <Pagination
                  totalCount={data?.totalCount ?? 0}
                  page={page}
                  pageSize={PAGE_SIZE}
                  pageSizeOptions={[PAGE_SIZE]}
                  onChange={setPage}
                  onPageSizeChange={() => undefined}
                />
              </div>
            )}
          </CardContent>
        </Card>
      </section>
      {isRollbackOpen && deployed && settings?.previousCommitId && (
        <RollbackDialog liveCommit={deployed} previousCommit={settings.previousCommitId} onClose={() => setIsRollbackOpen(false)} />
      )}
    </div>
  );
};
