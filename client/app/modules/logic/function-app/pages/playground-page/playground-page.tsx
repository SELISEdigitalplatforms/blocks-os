import { useMemo, useState } from "react";
import { Link, useSearchParams } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { Rocket } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import { PageHeader } from "@/components/page-header/page-header";
import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { playgroundCallOf } from "@/modules/logic/function-app/components/runs-panel/playground-replays";
import { LoadError } from "@/modules/logic/function-app/components/os-pages/load-error";
import { PlaygroundSidebar } from "@/modules/logic/function-app/pages/playground-page/sidebar/playground-sidebar";
import { PlaygroundWorkspace } from "@/modules/logic/function-app/pages/playground-page/playground-workspace";
import { usePlaygroundPage, type PlaygroundPageModel } from "@/modules/logic/function-app/pages/playground-page/use-playground-page";
import type { ISavedFolder, ISavedRequest } from "@/modules/logic/function-app/types/playground.types";
import { draftOfSaved } from "@/modules/logic/function-app/utils/playground/saved";
import { localId, newDraft, splitAddress, type IKeyValue, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

/** The call a `?runId=` link replays (a run this browser sent from the Playground), as a new tab. */
export const replayDraft = (runId: string | null): IRequestDraft | null => {
  const replay = runId ? playgroundCallOf(runId) : null;
  if (!replay) return null;
  const { method, path: address, body = "", headers = {} } = replay.input;
  const { path, params } = splitAddress(address);
  const rows: IKeyValue[] = Object.entries(headers).map(([name, value]) => ({ id: localId("kv"), name, value, enabled: true }));
  return newDraft({ functionId: replay.functionId, method, path, params: params ?? [], headers: rows, body, bodyMode: body ? "json" : "none" });
};

type PendingDelete = { kind: "request"; item: ISavedRequest } | { kind: "folder"; item: ISavedFolder } | null;

/** Real calls of the live version: a Postman-style client for the project's functions. Calls count as normal runs. */
export const PlaygroundPage = () => {
  const tenantKey = useProjectStore().selectedProject?.tenantId ?? "";
  const userId = useAuthStore((state) => state.user?.sub ?? null);
  const [params] = useSearchParams();
  const runId = params.get("runId");
  const initial = useMemo(() => replayDraft(runId), [runId]);
  // The view mounts once the project and the user are known, so it never restarts (and drops tabs) when they load.
  if (!tenantKey || !userId) return <Skeleton className="h-[480px] w-full" />;
  // Keyed, so history, variables and tabs are read again when the project or the user changes.
  return <PlaygroundView key={`${tenantKey}:${userId}:${runId ?? ""}`} tenantKey={tenantKey} userId={userId} initial={initial} linkedFunction={params.get("functionId")} />;
};

const NothingDeployed = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <div className="flex flex-col items-start gap-3 rounded-lg border bg-card p-6">
      <div className="flex items-center gap-2 font-semibold">
        <Rocket className="h-5 w-5" aria-hidden="true" />
        <span>{t("PG.NOTHING_DEPLOYED")}</span>
      </div>
      <p className="text-sm text-medium-emphasis">{t("PG.NOTHING_DEPLOYED_TEXT")}</p>
      <Button asChild>
        <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("PG.GO_TO_DEPLOY")}</Link>
      </Button>
    </div>
  );
};

const useDeleteSaved = (model: PlaygroundPageModel) => {
  const [pending, setPending] = useState<PendingDelete>(null);
  const confirm = async () => {
    if (!pending) return;
    try {
      if (pending.kind === "request") await model.savedActions.deleteRequest.mutateAsync({ id: pending.item.id, version: pending.item.version });
      else await model.savedActions.deleteFolder.mutateAsync({ id: pending.item.id, version: pending.item.version });
    } catch (error) {
      model.reportError(error);
    }
    setPending(null);
  };
  return { pending, setPending, confirm };
};

interface IPlaygroundViewProps {
  tenantKey: string;
  userId: string | null;
  initial: IRequestDraft | null;
  /** The function a `?functionId=` link opens. */
  linkedFunction: string | null;
}

const PlaygroundView = ({ tenantKey, userId, initial, linkedFunction }: Readonly<IPlaygroundViewProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const model = usePlaygroundPage({ tenantKey, userId, initial });
  const removal = useDeleteSaved(model);
  const version = model.deployedCommitId ? shortId(model.deployedCommitId) : undefined;
  const loading = model.settings.isLoading || (!!model.deployedCommitId && model.deployed.isLoading);

  // A `?functionId=` link (no replay) opens that function's first entry once the list is loaded.
  const [linkHandled, setLinkHandled] = useState(!!initial || !linkedFunction);
  if (!linkHandled && model.functions.length > 0) {
    setLinkHandled(true);
    const linked = model.functions.find((fn) => fn.id === linkedFunction);
    if (linked?.entries[0]) model.openEntry(linked, linked.entries[0]);
  }

  const body = () => {
    if (model.settings.isError || model.deployed.isError) {
      return <LoadError title={t("PG.LOAD_ERROR")} onRetry={() => Promise.all([model.settings.refetch(), model.deployed.refetch()])} />;
    }
    if (loading) return <Skeleton className="h-[480px] w-full" />;
    if (!model.deployedCommitId) return <NothingDeployed />;
    return (
      <div className="grid min-h-[720px] overflow-hidden rounded-lg border bg-card lg:min-h-0 lg:flex-1 lg:grid-cols-[268px_minmax(0,1fr)] lg:grid-rows-[minmax(0,1fr)]">
        <PlaygroundSidebar
          functions={model.functions}
          folders={model.saved.data?.folders ?? []}
          saved={model.saved.data?.requests ?? []}
          savedLoading={model.saved.isLoading}
          history={model.history}
          selectedKey={null}
          selectedSavedId={model.active.savedId}
          onOpenEntry={model.openEntry}
          onRunSchedule={model.runSchedule}
          onOpenSaved={(request) => model.tabs.open(draftOfSaved(request))}
          onDeleteSaved={(item) => removal.setPending({ kind: "request", item })}
          onDeleteFolder={(item) => removal.setPending({ kind: "folder", item })}
          onNewFolder={(name) => model.savedActions.createFolder.mutateAsync(name).catch(model.reportError)}
          onLoadHistory={model.loadHistoryEntry}
        />
        <PlaygroundWorkspace model={model} tenantKey={tenantKey} userId={userId} />
      </div>
    );
  };

  return (
    <div className="flex flex-col lg:h-[calc(100dvh-60px)] lg:min-h-[560px]">
      <div className="shrink-0 px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex min-h-0 flex-1 flex-col gap-5 px-6 pb-4">
        <PageHeader
          className="mb-0 sm:mb-0"
          title={t("PG.TITLE")}
          description={t("PG.SUBTITLE")}
          actions={
            <div className="flex items-center gap-3">
              <span className="flex items-center gap-1.5 text-xs">
                <span className={`h-2 w-2 rounded-full ${version ? "bg-success" : "bg-muted-foreground"}`} />
                <span>{version ? t("PG.CALLS_LIVE", { version }) : t("PG.NOT_LIVE")}</span>
              </span>
              <Button variant="outline" asChild>
                <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("PG.BACK")}</Link>
              </Button>
            </div>
          }
        />
        {body()}
      </section>
      <ConfirmDialog
        open={removal.pending !== null}
        onOpenChange={(open) => !open && removal.setPending(null)}
        title={t(removal.pending?.kind === "folder" ? "PG.DELETE_FOLDER_TITLE" : "PG.DELETE_REQUEST_TITLE")}
        description={t(removal.pending?.kind === "folder" ? "PG.DELETE_FOLDER_TEXT" : "PG.DELETE_REQUEST_TEXT", { name: removal.pending?.item.name ?? "" })}
        confirmLabel={t("PG.DELETE")}
        cancelLabel={t("PG.CANCEL")}
        destructive
        onConfirm={() => removal.confirm().catch(() => undefined)}
      />
    </div>
  );
};
