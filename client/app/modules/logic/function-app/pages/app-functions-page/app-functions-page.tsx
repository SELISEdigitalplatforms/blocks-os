import { useMemo, useState } from "react";
import { useNavigate } from "react-router";
import { parseAsString, parseAsStringLiteral, useQueryStates } from "nuqs";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Plus, RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { FunctionIcon } from "@/modules/logic/components/nav-icons";
import { PAGE_SIZE_OPTIONS, Pagination } from "@/modules/logic/components/ui-kits/pagination/pagination";
import { FunctionsFilterToolBar } from "@/modules/logic/functions/components/functions-filter-toolbar";
import { useFunctionsFilterQueryParams } from "@/modules/logic/functions/hooks/use-functions-filter-query-params";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { LastDeployBanner } from "@/modules/logic/function-app/components/last-deploy-banner/last-deploy-banner";
import { AppStatusLine } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { AppFunctionsTable } from "@/modules/logic/function-app/components/app-functions-table/app-functions-table";
import { AppHeaderActions } from "@/modules/logic/function-app/components/app-header-actions/app-header-actions";
import { DeleteFunctionDialog } from "@/modules/logic/function-app/components/delete-function-dialog/delete-function-dialog";
import { DiscardDialog } from "@/modules/logic/function-app/components/discard-dialog/discard-dialog";
import { FilePanel } from "@/modules/logic/function-app/components/files-tab/file-panel";
import { FileTree } from "@/modules/logic/function-app/components/files-tab/file-tree";
import { NewFunctionDialog } from "@/modules/logic/function-app/components/new-function-dialog/new-function-dialog";
import { useDeployedSnapshot, useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import { showErrorToast } from "@/hooks/use-toast";
import { useSaveFiles } from "@/modules/logic/function-app/hooks/use-workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { newFileContents } from "@/modules/logic/function-app/utils/new-file";
import { filterRows, functionRows } from "@/modules/logic/function-app/utils/function-list";
import { parseMiddlewareSettings } from "@/modules/logic/function-app/utils/settings-files";
import { changeCount, middlewareNameOfSettings } from "@/modules/logic/function-app/utils/workspace";

const TABS = ["functions", "files"] as const;
const MODES = ["changes", "edit"] as const;

const EmptyFunctions = ({ onCreate }: { onCreate: () => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex min-h-[320px] flex-col items-center justify-center px-6 py-12 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-md bg-primary/10 text-primary">
        <FunctionIcon className="h-7 w-7" />
      </div>
      <h4 className="mt-5 text-lg font-semibold text-high-emphasis">{t("LIST.EMPTY_TITLE")}</h4>
      <p className="mt-2 max-w-md text-sm text-muted-foreground">{t("LIST.EMPTY_TEXT")}</p>
      <Button className="mt-6 gap-2" size="sm" onClick={onCreate}>
        <Plus className="h-4 w-4" />
        {t("HEADER.NEW_FUNCTION")}
      </Button>
    </div>
  );
};

const ListError = ({ onRetry }: { onRetry: () => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col items-center gap-3 py-14 text-center">
        <p className="text-sm font-semibold">{t("LIST.ERROR_TITLE")}</p>
        <p className="max-w-md text-xs text-medium-emphasis">{t("LIST.ERROR_TEXT")}</p>
        <Button variant="outline" size="sm" className="gap-1.5" onClick={onRetry}>
          <RotateCcw className="h-3.5 w-3.5" />
          {t("common:RETRY")}
        </Button>
      </CardContent>
    </Card>
  );
};

/** The Functions page of a `pods` tenant: Functions | Files tabs over the tenant workspace. */
export const AppFunctionsPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const [view, setView] = useQueryStates(
    {
      tab: parseAsStringLiteral(TABS).withDefault("functions"),
      file: parseAsString.withDefault(""),
      mode: parseAsStringLiteral(MODES).withDefault("changes"),
      add: parseAsString.withDefault(""),
    },
    { clearOnDefault: true },
  );
  const { queryParams, setQueryParams } = useFunctionsFilterQueryParams();
  const { workspace, snapshot, isLoading, isError, refetch } = useWorkspaceSnapshot();
  const { settings, snapshot: deployed } = useDeployedSnapshot();
  const [isNewFunctionOpen, setIsNewFunctionOpen] = useState(false);
  const [isDiscardOpen, setIsDiscardOpen] = useState(false);
  const saveFiles = useSaveFiles();
  const [isCommitOpen, setIsCommitOpen] = useState(false);
  const [pendingDelete, setPendingDelete] = useState<string | null>(null);

  const rows = useMemo(() => functionRows(workspace, snapshot, deployed, settings), [workspace, snapshot, deployed, settings]);
  const filtered = filterRows(rows, queryParams);
  const page = queryParams.page;
  const pageSize = queryParams.pageSize;
  const pageRows = filtered.slice(page * pageSize, (page + 1) * pageSize);
  const hasFilters = !!queryParams.search || !!queryParams.status;
  const changes = changeCount(workspace);
  const middlewareOrders = [...snapshot.keys()]
    .filter((path) => middlewareNameOfSettings(path))
    .map((path) => parseMiddlewareSettings(snapshot.get(path)).order);

  const createFile = async (path: string) => {
    if (!workspace) return false;
    try {
      await saveFiles.mutateAsync({ files: newFileContents(path, middlewareOrders), expectedVersion: workspace.version });
      setView({ tab: "files", file: path, mode: "edit", add: null });
      return true;
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("NEW_FILE.FAILED") });
      return false;
    }
  };

  const openFile = (path: string, mode: (typeof MODES)[number] = "changes") => setView({ tab: "files", file: path, mode });

  const functionsBody = () => {
    if (!isLoading && rows.length === 0) return <EmptyFunctions onCreate={() => setIsNewFunctionOpen(true)} />;
    if (!isLoading && filtered.length === 0 && hasFilters) {
      return (
        <div className="flex flex-col items-center gap-2 py-14 text-center text-sm text-medium-emphasis">
          <p>{t("LIST.NO_MATCHES")}</p>
          <button
            type="button"
            className="text-xs font-semibold text-primary hover:underline"
            onClick={() => setQueryParams((params) => ({ ...params, search: "", status: "", page: 0 }))}
          >
            {t("LIST.CLEAR_FILTERS")}
          </button>
        </div>
      );
    }
    return <AppFunctionsTable rows={pageRows} isLoading={isLoading} onDelete={(row) => setPendingDelete(row.id)} />;
  };

  const selectedFile = view.file || null;

  return (
    <section className="flex flex-col gap-6 p-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="min-w-0">
          <h1 className="text-2xl font-bold tracking-tight">{t("LIST.TITLE")}</h1>
          <p className="mt-1 text-sm text-medium-emphasis">{t("LIST.SUBTITLE")}</p>
          <AppStatusLine />
        </div>
        <AppHeaderActions
          showNewFunction={rows.length > 0}
          onNewFunction={() => setIsNewFunctionOpen(true)}
          commitOpen={isCommitOpen}
          onCommitOpenChange={setIsCommitOpen}
        />
      </div>

      <LastDeployBanner />

      <Tabs value={view.tab} onValueChange={(tab) => setView({ tab: tab as (typeof TABS)[number] })} className="flex flex-col gap-3">
        <div className="-mx-1 overflow-x-auto px-1 pb-0.5">
          <TabsList className="h-[42px] w-max bg-blocks-primary-shades-300">
            <TabsTrigger value="functions" className="h-8 gap-2 px-4 text-sm font-medium">
              {t("LIST.TAB_FUNCTIONS")}
              {rows.length > 0 && <span className="text-[10px] font-semibold text-low-emphasis">{rows.length}</span>}
            </TabsTrigger>
            <TabsTrigger value="files" className="h-8 gap-2 px-4 text-sm font-medium">
              {t("LIST.TAB_FILES")}
              {changes > 0 && <span className="text-[10px] font-semibold text-low-emphasis">{t("LIST.CHANGED", { count: changes })}</span>}
            </TabsTrigger>
          </TabsList>
        </div>

        <TabsContent value="functions" className="mt-0">
          {isError ? (
            <ListError onRetry={() => refetch()} />
          ) : (
            <Card>
              <CardHeader className="mb-4 flex flex-row items-center gap-3">
                <FunctionsFilterToolBar />
              </CardHeader>
              <CardContent>
                {functionsBody()}
                {filtered.length > 0 && (
                  <div className="mt-5 flex justify-end">
                    <Pagination
                      totalCount={filtered.length}
                      page={page}
                      pageSize={pageSize}
                      pageSizeOptions={PAGE_SIZE_OPTIONS}
                      onChange={(next) => setQueryParams((params) => ({ ...params, page: next }))}
                      onPageSizeChange={(next) => setQueryParams((params) => ({ ...params, pageSize: next, page: 0 }))}
                    />
                  </div>
                )}
              </CardContent>
            </Card>
          )}
        </TabsContent>

        <TabsContent value="files" className="mt-0">
          {isError && <ListError onRetry={() => refetch()} />}
          {workspace && (
            <div className="grid items-start gap-4 lg:grid-cols-[280px_minmax(0,1fr)]">
              <FileTree
                workspace={workspace}
                selected={selectedFile}
                onSelect={(path) => openFile(path)}
                onCreate={createFile}
                initialAdd={view.add || null}
                onDiscardAll={() => setIsDiscardOpen(true)}
              />
              {selectedFile ? (
                <FilePanel
                  workspace={workspace}
                  path={selectedFile}
                  mode={view.mode}
                  onModeChange={(mode) => setView({ mode })}
                  onCommit={() => setIsCommitOpen(true)}
                  snapshot={snapshot}
                />
              ) : (
                <Card className="flex min-h-[320px] items-center justify-center p-10 text-sm text-medium-emphasis">
                  {t("FILES.PICK_A_FILE")}
                </Card>
              )}
            </div>
          )}
        </TabsContent>
      </Tabs>

      <NewFunctionDialog
        open={isNewFunctionOpen}
        onOpenChange={setIsNewFunctionOpen}
        onCreated={(id) => navigate(scoped(FUNCTION_APP_ROUTES.DETAIL(id)))}
      />
      <DiscardDialog open={isDiscardOpen} onOpenChange={setIsDiscardOpen} />
      <DeleteFunctionDialog functionId={pendingDelete} onOpenChange={(open) => !open && setPendingDelete(null)} />
    </section>
  );
};
