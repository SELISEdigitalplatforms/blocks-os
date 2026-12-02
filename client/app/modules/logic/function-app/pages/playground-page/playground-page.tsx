import { useMemo, useState } from "react";
import { Link, useNavigate, useSearchParams } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { PageHeader } from "@/components/page-header/page-header";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { CallResult } from "@/modules/logic/function-app/components/call-result/call-result";
import { playgroundCallOf, rememberPlaygroundCall } from "@/modules/logic/function-app/components/runs-panel/playground-replays";
import { LoadError } from "@/modules/logic/function-app/components/os-pages/load-error";
import { useCallAddress } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useFunctionCall } from "@/modules/logic/function-app/hooks/use-function-call";
import { PlaygroundSidebar } from "@/modules/logic/function-app/pages/playground-page/playground-sidebar";
import { RequestCard } from "@/modules/logic/function-app/pages/playground-page/playground-request";
import type { IFunctionCallResult } from "@/modules/logic/function-app/services/function-app.service";
import type { IFunctionEntry } from "@/modules/logic/function-app/types/settings.types";
import { primaryRoute } from "@/modules/logic/function-app/utils/function-list";
import {
  EMPTY_DRAFT,
  addCall,
  callHeaders,
  callPath,
  callSnippets,
  draftOfCall,
  hasBody,
  loadHistory,
  saveHistory,
  withoutAuthorization,
  type IPlaygroundCall,
  type IPlaygroundDraft,
} from "@/modules/logic/function-app/utils/playground";

/** When a call is sent (the run's log tail is followed from then). */
const currentTime = () => Date.now();

/** The call a `?runId=` link replays (a run this browser sent from the Playground), as a draft. */
const replayOf = (runId: string | null) => {
  const replay = runId ? playgroundCallOf(runId) : null;
  if (!replay) return null;
  const { method, path, body = "", headers = {} } = replay.input;
  const draft = draftOfCall({ id: 0, functionId: replay.functionId, method, path, body, headers, status: 0, durationMs: 0, at: 0 });
  return { draft, functionId: replay.functionId };
};

/** Real calls of the live version, as their callers make them. Calls count as normal runs. */
export const PlaygroundPage = () => {
  const tenantKey = useProjectStore().selectedProject?.tenantId ?? "";
  const userId = useAuthStore((state) => state.user?.sub ?? null);
  const [params] = useSearchParams();
  const runId = params.get("runId");
  const replay = useMemo(() => replayOf(runId), [runId]);
  // Keyed, so the saved calls are read again when the project or the user changes.
  return (
    <PlaygroundView
      key={`${tenantKey}:${userId}:${runId ?? ""}`}
      tenantKey={tenantKey}
      userId={userId}
      replay={replay}
      linkedFunction={params.get("functionId")}
    />
  );
};

interface IPlaygroundViewProps {
  tenantKey: string;
  userId: string | null;
  /** The call a `?runId=` link replays, if this browser sent it. */
  replay: ReturnType<typeof replayOf>;
  /** The function a `?functionId=` link picks. */
  linkedFunction: string | null;
}

const PlaygroundView = ({ tenantKey, userId, replay, linkedFunction }: Readonly<IPlaygroundViewProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { functions, isLoading, isError, refetch } = useAppModel();
  const { data: settings } = useFunctionAppSettings();
  const call = useFunctionCall();
  const [selected, setSelected] = useState<string | null>(replay?.functionId ?? null);
  const [draft, setDraft] = useState<IPlaygroundDraft>(replay?.draft ?? EMPTY_DRAFT);
  const [bodyKey, setBodyKey] = useState(0);
  const [result, setResult] = useState<{ value: IFunctionCallResult; sentAt: number } | null>(null);
  const [history, setHistory] = useState<IPlaygroundCall[]>(() => loadHistory(tenantKey, userId));
  const version = settings?.deployedCommitId ? shortId(settings.deployedCommitId) : undefined;
  const address = useCallAddress(callPath(draft));
  const canSend = !!tenantKey && !!version;

  const show = (next: IPlaygroundDraft, functionId: string | null) => {
    setSelected(functionId);
    setDraft(next);
    setBodyKey((key) => key + 1);
    setResult(null);
  };

  const pick = (fn: IFunctionEntry) => {
    const route = primaryRoute(fn);
    show({ ...EMPTY_DRAFT, method: route?.method ?? "POST", path: route?.path ?? `/${fn.id}` }, fn.id);
  };

  // A `?functionId=` link (no replay of its run here) picks that function once the list is loaded.
  const [linkHandled, setLinkHandled] = useState(!!replay || !linkedFunction);
  if (!linkHandled && functions.length > 0) {
    setLinkHandled(true);
    const linked = functions.find((fn) => fn.id === linkedFunction);
    if (linked) pick(linked);
  }

  const send = async (input: IPlaygroundDraft, functionId: string | null) => {
    const sentAt = currentTime();
    const headers = callHeaders(input);
    const body = hasBody(input.method) ? input.body : undefined;
    try {
      const value = await call.mutateAsync({ method: input.method, path: callPath(input), body, headers });
      setResult({ value, sentAt });
      if (functionId) {
        rememberPlaygroundCall(value.requestId, { functionId, input: { method: input.method, path: callPath(input), body, headers: withoutAuthorization(headers) } });
      }
      const saved: IPlaygroundCall = {
        id: sentAt,
        functionId: functionId ?? "",
        method: input.method,
        path: callPath(input),
        body: input.body,
        headers: withoutAuthorization(headers),
        status: value.status,
        durationMs: value.durationMs,
        at: sentAt,
      };
      const next = addCall(history, saved);
      setHistory(next);
      saveHistory(tenantKey, userId, next);
    } catch (error) {
      showErrorToast({ errors: error instanceof Error ? error.message : t("TEST.FAILED") });
    }
  };

  const runAgain = async (saved: IPlaygroundCall) => {
    const next = draftOfCall(saved);
    show(next, saved.functionId || null);
    await send(next, saved.functionId || null);
  };

  const copy = async (kind: "curl" | "fetch") => {
    const snippets = callSnippets(address, tenantKey, draft.method, callHeaders(draft), hasBody(draft.method) ? draft.body : undefined);
    try {
      await navigator.clipboard.writeText(kind === "curl" ? snippets.curl : snippets.fetchCode);
      showSuccessToast({ description: t("TRIGGER.COPIED") });
    } catch {
      showErrorToast({ errors: t("TRIGGER.COPY_FAILED") });
    }
  };

  const openRun = (requestId: string) => navigate(`${scoped(FUNCTION_APP_ROUTES.LIST)}?runId=${encodeURIComponent(requestId)}`);

  const body = () => {
    if (isError) return <LoadError title={t("OS_PAGES.PLAYGROUND_ERROR_TITLE")} onRetry={() => refetch()} />;
    return (
      <div className="grid items-start gap-4 lg:grid-cols-[260px_minmax(0,1fr)]">
        <PlaygroundSidebar
          functions={functions}
          isLoading={isLoading}
          selected={selected}
          history={history}
          canRun={canSend && !call.isPending}
          onPick={pick}
          onLoad={(saved) => show(draftOfCall(saved), saved.functionId || null)}
          onRunAgain={(saved) => runAgain(saved)}
        />
        <div className="flex min-w-0 flex-col gap-4">
          <RequestCard
            draft={draft}
            bodyKey={bodyKey}
            sending={call.isPending}
            canSend={canSend}
            onChange={(patch) => setDraft((current) => ({ ...current, ...patch }))}
            onSend={() => send(draft, selected)}
            onCopy={(kind) => copy(kind)}
          />
          {result && (
            <Card>
              <CardContent className="p-5">
                <CallResult result={result.value} sentAt={result.sentAt} version={version} onOpenRun={selected ? openRun : undefined} />
              </CardContent>
            </Card>
          )}
        </div>
      </div>
    );
  };

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-5 px-6 pb-8">
        <PageHeader
          className="mb-0 sm:mb-0"
          title={t("PLAYGROUND.TITLE")}
          description={
            <>
              <span className="block">{t("PLAYGROUND.SUBTITLE")}</span>
              <span className="mt-1 flex items-center gap-1.5 text-xs">
                <span className={`h-2 w-2 rounded-full ${version ? "bg-success" : "bg-muted-foreground"}`} />
                <span>{version ? t("OS_PAGES.CALLS_LIVE_VERSION", { version }) : t("OS_PAGES.NOT_LIVE_YET")}</span>
              </span>
            </>
          }
          actions={
            <Button variant="outline" asChild>
              <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("DETAIL.BACK")}</Link>
            </Button>
          }
        />
        {body()}
      </section>
    </div>
  );
};
