import { useMemo, useState } from "react";
import { Link, useLocation, useNavigate, useParams } from "react-router";
import { parseAsString, parseAsStringLiteral, useQueryStates } from "nuqs";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { CodeTab, SIDE_PANELS } from "@/modules/logic/function-app/components/detail/code-tab";
import { MiddlewareTab } from "@/modules/logic/function-app/components/detail/middleware-tab";
import { ConfigurationTab } from "@/modules/logic/function-app/components/detail/configuration-tab";
import { RunDetail, RunsList } from "@/modules/logic/function-app/components/detail/runs-tab";
import { ScheduleCard } from "@/modules/logic/function-app/components/detail/schedule-card";
import { ActionsCard, WebRequestCard } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { DeleteFunctionDialog } from "@/modules/logic/function-app/components/delete-function-dialog/delete-function-dialog";
import { HistoryTable } from "@/modules/logic/function-app/components/history-table/history-table";
import { SaveConflictBanner } from "@/modules/logic/function-app/components/save-conflict/save-conflict";
import { useFileDraft } from "@/modules/logic/function-app/hooks/use-file-draft";
import { useHistory } from "@/modules/logic/function-app/hooks/use-workspace";
import { useRuns } from "@/modules/logic/function-app/hooks/use-monitor";
import { useTenantStatus } from "@/modules/logic/function-app/hooks/use-deploys";
import { useSettingsDraft } from "@/modules/logic/function-app/hooks/use-settings-draft";
import { useDeployedSnapshot, useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import { DetailHeader } from "@/modules/logic/function-app/pages/app-function-detail-page/detail-header";
import { chainFor } from "@/modules/logic/function-app/utils/middleware-match";
import { envUsesIn } from "@/modules/logic/function-app/utils/code-scan";
import { functionRows, primaryRoute } from "@/modules/logic/function-app/utils/function-list";
import { parseFunctionSettings, parseMiddlewareSettings, serializeSettings, toFunctionEntry, toMiddlewareEntry } from "@/modules/logic/function-app/utils/settings-files";
import { functionPathIn, functionSettingsFile, middlewareNameOfSettings } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const TABS = ["code", "trigger", "middleware", "configuration", "runs", "history"] as const;
type DetailTab = (typeof TABS)[number];

const TAB_KEYS: Record<DetailTab, string> = {
  code: "DETAIL.TAB_CODE",
  trigger: "DETAIL.TAB_TRIGGER",
  middleware: "DETAIL.TAB_MIDDLEWARE",
  configuration: "DETAIL.TAB_CONFIGURATION",
  runs: "DETAIL.TAB_RUNS",
  history: "DETAIL.TAB_HISTORY",
};

const NotFound = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <Card className="m-6">
      <CardContent className="flex flex-col items-center gap-3 py-14 text-center">
        <p className="text-sm font-semibold">{t("DETAIL.NOT_FOUND")}</p>
        <Link to={scoped(FUNCTION_APP_ROUTES.LIST)} className="text-xs font-semibold text-primary hover:underline">
          {t("DETAIL.BACK")}
        </Link>
      </CardContent>
    </Card>
  );
};

/** One function of a `pods` tenant: Code, Trigger, Configuration, Runs and History. */
export const AppFunctionDetailPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { functionId = "" } = useParams();
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const [view, setView] = useQueryStates(
    {
      tab: parseAsStringLiteral(TABS).withDefault("code"),
      side: parseAsStringLiteral(SIDE_PANELS).withDefault("environment"),
      runId: parseAsString.withDefault(""),
    },
    { clearOnDefault: true },
  );
  const { workspace, snapshot, isLoading } = useWorkspaceSnapshot();
  const projectEnvironment = useProjectStore().selectedProject?.environment?.toLowerCase();
  const { settings, snapshot: deployed } = useDeployedSnapshot();
  const { data: status } = useTenantStatus();
  const codePath = functionPathIn(workspace, functionId);
  const draft = useFileDraft(codePath);
  const settingsPath = functionSettingsFile(functionId);
  const fnSettings = useSettingsDraft<IFunctionSettings>(settingsPath, snapshot.get(settingsPath), parseFunctionSettings, serializeSettings);
  const { data: runs } = useRuns(functionId, 0, 1);
  const { data: history } = useHistory(0, 50, codePath);
  const [isCommitOpen, setIsCommitOpen] = useState(false);
  const [isDeleteOpen, setIsDeleteOpen] = useState(false);

  const row = useMemo(
    () => functionRows(workspace, snapshot, deployed, settings).find((item) => item.id === functionId),
    [workspace, snapshot, deployed, settings, functionId],
  );
  const middleware = useMemo(
    () =>
      [...snapshot.keys()]
        .map((path) => [path, middlewareNameOfSettings(path)] as const)
        .filter((pair): pair is readonly [string, string] => pair[1] !== null)
        .map(([path, name]) => toMiddlewareEntry(name, parseMiddlewareSettings(snapshot.get(path)))),
    [snapshot],
  );

  const tagsInUse = [...new Set(functionRows(workspace, snapshot, null, settings).flatMap((item) => item.entry.tags))];

  if (isLoading) return <LogicPageFallback />;
  if (!row) return <NotFound />;

  const entry = toFunctionEntry(functionId, fnSettings.value);
  const route = primaryRoute(entry);
  const methods = [...new Set(entry.routes.map((item) => item.method))];
  const isDirty = draft.isDirty || fnSettings.isDirty;
  const uses = envUsesIn(draft.draft, settings?.config ?? {}, settings?.secretNames ?? []);
  const liveCommit = row.status === "Draft" ? null : (settings?.deployedCommitId ?? null);

  const save = async (): Promise<boolean> => {
    try {
      const codeSaved = draft.isDirty ? await draft.saveDraft() : true;
      const settingsSaved = codeSaved && (await fnSettings.save());
      if (codeSaved && settingsSaved) showSuccessToast({ description: t("FILES.SAVED") });
      return codeSaved && settingsSaved;
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
      return false;
    }
  };

  const openRun = (requestId: string) => setView({ tab: "runs", runId: requestId });
  const chain = chainFor(entry, middleware, { environment: projectEnvironment, ignoreSkips: true });
  const tabBadge: Partial<Record<DetailTab, number>> = {
    middleware: chain.before.length + chain.after.length,
    runs: runs?.totalCount,
    history: history?.totalCount,
  };

  return (
    <div className="flex min-h-screen flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={{ [pathname]: entry.name }} />
      </div>
      <div className="flex-1 space-y-4 px-6 pb-8">
        <DetailHeader
          functionId={functionId}
          codePath={codePath}
          name={entry.name}
          status={row.status}
          mark={row.mark}
          methods={methods}
          path={route?.path ?? `/${functionId}`}
          liveCommit={liveCommit}
          isDirty={isDirty}
          isSaving={draft.isSaving || fnSettings.isSaving}
          onSave={() => save()}
          commitOpen={isCommitOpen}
          onCommitOpenChange={setIsCommitOpen}
          onBeforeCommit={() => (isDirty ? save() : Promise.resolve(true))}
        />

        {draft.conflict && (
          <SaveConflictBanner
            path={codePath}
            conflict={draft.conflict}
            mine={draft.draft}
            onReloadTheirs={draft.reloadTheirs}
            onKeepMine={() => draft.keepMine()}
          />
        )}

        <Tabs value={view.tab} onValueChange={(tab) => setView({ tab: tab as DetailTab, runId: null })} className="flex flex-col gap-3">
          <div className="-mx-1 overflow-x-auto px-1 pb-0.5">
            <TabsList className="h-[42px] w-max bg-blocks-primary-shades-300">
              {TABS.map((tab) => (
                <TabsTrigger key={tab} value={tab} className="h-8 gap-2 px-4 text-sm font-medium">
                  {t(TAB_KEYS[tab])}
                  {!!tabBadge[tab] && <span className="text-[10px] font-semibold text-low-emphasis">{tabBadge[tab]}</span>}
                </TabsTrigger>
              ))}
            </TabsList>
          </div>

          <TabsContent value="code" className="mt-0">
            <CodeTab
              path={codePath}
              code={draft.draft}
              onCodeChange={draft.setDraft}
              mark={row.mark}
              findings={draft.findings}
              side={view.side}
              onSideChange={(side) => setView({ side })}
              uses={uses}
              maxPods={status?.plan?.maxPods ?? null}
            />
          </TabsContent>

          <TabsContent value="trigger" className="mt-0 flex flex-col gap-4">
            <p className="text-sm text-medium-emphasis">{t("TRIGGER.INTRO")}</p>
            <WebRequestCard settings={fnSettings.value} onChange={fnSettings.patch} functionId={functionId} />
            <ActionsCard settings={fnSettings.value} onChange={fnSettings.patch} />
            <ScheduleCard key={settingsPath} settings={fnSettings.value} onChange={fnSettings.patch} />
          </TabsContent>

          <TabsContent value="middleware" className="mt-0">
            <MiddlewareTab entry={entry} settings={fnSettings.value} middleware={middleware} onChange={fnSettings.patch} tagsInUse={tagsInUse} />
          </TabsContent>

          <TabsContent value="configuration" className="mt-0">
            <ConfigurationTab
              uses={uses}
              settings={fnSettings.value}
              onChange={fnSettings.patch}
              onDelete={() => setIsDeleteOpen(true)}
            />
          </TabsContent>

          <TabsContent value="runs" className="mt-0">
            {view.runId ? (
              <RunDetail requestId={view.runId} onBack={() => setView({ runId: null })} />
            ) : (
              <RunsList functionId={functionId} onOpenRun={openRun} />
            )}
          </TabsContent>

          <TabsContent value="history" className="mt-0">
            <Card>
              <CardContent className="flex flex-col gap-3 p-5">
                <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-medium-emphasis">
                  <span>{t("HISTORY.FILE_ONLY", { path: codePath })}</span>
                  <Link to={scoped(FUNCTION_APP_ROUTES.HISTORY)} className="font-semibold text-primary hover:underline">
                    {t("HISTORY.FULL")}
                  </Link>
                </div>
                <HistoryTable
                  commits={history?.items ?? []}
                  isLoading={!history}
                  deployedCommitId={settings?.deployedCommitId ?? null}
                  previousCommitId={settings?.previousCommitId}
                  pending={row.mark}
                />
              </CardContent>
            </Card>
          </TabsContent>
        </Tabs>
      </div>
      <DeleteFunctionDialog
        functionId={isDeleteOpen ? functionId : null}
        onOpenChange={setIsDeleteOpen}
        onDeleted={() => navigate(scoped(FUNCTION_APP_ROUTES.LIST))}
      />
    </div>
  );
};
