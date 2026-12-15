import { useNavigate } from "react-router";
import { useProjectStore, useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { getProxyPublicHost } from "@/modules/logic/proxy/constants/proxy.constant";
import { CodeDialog, ConfirmLiveCallDialog, CurlImportDialog, SaveRequestDialog } from "@/modules/logic/function-app/pages/playground-page/dialogs/playground-dialogs";
import { RequestTabs } from "@/modules/logic/function-app/pages/playground-page/parts/request-tabs";
import { SplitPane } from "@/modules/logic/function-app/pages/playground-page/parts/split-pane";
import { InboxBuilder } from "@/modules/logic/function-app/pages/playground-page/request/inbox-builder";
import { RequestBar } from "@/modules/logic/function-app/pages/playground-page/request/request-bar";
import { RequestBuilder } from "@/modules/logic/function-app/pages/playground-page/request/request-builder";
import { WebSocketClient } from "@/modules/logic/function-app/pages/playground-page/request/websocket-client";
import { ResponsePanel } from "@/modules/logic/function-app/pages/playground-page/response/response-panel";
import type { PlaygroundPageModel } from "@/modules/logic/function-app/pages/playground-page/use-playground-page";
import { buildCall } from "@/modules/logic/function-app/utils/playground/build-call";
import { localId, newDraft, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import { hideToken, snippetFor, type SnippetLanguage } from "@/modules/logic/function-app/utils/playground/snippets";
import { withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";

/** Shown instead of a call when no project is selected: the project key would be empty. */
const PickProjectNote = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <p role="note" className="rounded-md border border-warning-300 p-2 text-xs text-warning-800">
      {t("PG.PICK_PROJECT_FIRST")}
    </p>
  );
};

/** Request builder of the active tab: HTTP, Action / schedule, or WebSocket. */
const RequestArea = ({ model, onCopyCurl }: Readonly<{ model: PlaygroundPageModel; onCopyCurl: () => void }>) => {
  const { active, tabs, runner } = model;
  const change = (patch: Partial<IRequestDraft>) => tabs.update(active.id, patch);
  const sending = runner.runs[active.id]?.phase === "sending";
  const hasProject = !!model.tenantKey;
  const canSend = !!model.deployedCommitId && hasProject;
  if (active.kind === "action" || active.kind === "schedule") {
    return (
      <div className="flex flex-col gap-3 p-4">
        {!hasProject && <PickProjectNote />}
        <InboxBuilder draft={active} fn={model.fnOf(active)} sending={sending} canSend={canSend} onChange={change} onSend={() => model.send(active)} onSave={() => model.setDialog("save")} />
      </div>
    );
  }
  return (
    <div className="flex flex-col gap-3 p-4">
      {!hasProject && <PickProjectNote />}
      <RequestBar
        draft={active}
        sending={sending}
        canSend={canSend}
        onChange={change}
        onSend={() => model.send(active)}
        onStop={() => runner.stop(active.id)}
        onSave={() => model.setDialog("save")}
        onCode={() => model.setDialog("code")}
        onCopyCurl={onCopyCurl}
        onImportCurl={() => model.setDialog("curl")}
      />
      <RequestBuilder
        draft={active}
        schema={model.fnOf(active)?.schema}
        tab={model.builderTab}
        onTab={model.setBuilderTab}
        onChange={change}
        variables={model.variables}
        onVariables={model.changeVariables}
        missing={model.missing}
        tenantKey={model.tenantKey}
        values={model.values}
      />
    </div>
  );
};

/** Tabs, the request (top) and the answer (bottom) with a movable line between them, plus the dialogs. */
export const PlaygroundWorkspace = ({ model, tenantKey, userId }: Readonly<{ model: PlaygroundPageModel; tenantKey: string; userId: string | null }>) => {
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const project = useProjectStore().selectedProject;
  const { t } = useT(FUNCTION_APP_MODULE);
  const { active, tabs, runner } = model;
  const run = runner.runs[active.id];
  const openRun = (requestId: string) => navigate(`${scoped(FUNCTION_APP_ROUTES.LIST)}?runId=${encodeURIComponent(requestId)}`);

  const codeFor = (language: SnippetLanguage, withToken: boolean) => {
    const spec = buildCall(active, model.values);
    const headers = withTenantKey(spec.headers, tenantKey);
    const form = active.bodyMode === "form" && spec.body instanceof FormData
      ? active.formFields.filter((row) => row.enabled && row.name.trim()).map((row) => ({ name: row.name.trim(), value: row.value, file: row.file?.name }))
      : undefined;
    return snippetFor(language, {
      method: spec.method,
      url: `${getProxyPublicHost(project)}${FUNCTION_CALL_PREFIX}${spec.path}`,
      headers: withToken ? headers : hideToken(headers),
      body: form ? undefined : spec.bodyText,
      form,
    });
  };

  /** The open request as one curl command; never with a token. */
  const copyCurl = async () => {
    try {
      await navigator.clipboard.writeText(codeFor("curl", false));
      showSuccessToast({ description: t("PG.COPIED") });
    } catch {
      showErrorToast({ errors: t("PG.COPY_FAILED") });
    }
  };

  const importCurl = (patch: Partial<IRequestDraft>, removed: string[]) => {
    tabs.open(newDraft(patch));
    model.setBuilderTab(patch.bodyMode && patch.bodyMode !== "none" ? "body" : "params");
    model.setDialog(null);
    showSuccessToast({ description: removed.length > 0 ? t("PG.CURL_IMPORTED_STRIPPED", { names: removed.join(", ") }) : t("PG.CURL_IMPORTED") });
  };

  const bottom = (
    <ResponsePanel
      key={active.id}
      run={run}
      onStop={() => runner.stop(active.id)}
      onRetry={() => model.send(active)}
      onOpenRun={openRun}
      onEditTests={() => model.setBuilderTab("tests")}
      onAddToken={() => {
        tabs.update(active.id, { authMode: "bearer" });
        model.setBuilderTab("auth");
      }}
    />
  );

  return (
    <div className="flex min-h-0 min-w-0 flex-col">
      <RequestTabs
        tabs={tabs.tabs}
        activeId={tabs.activeId}
        dirty={tabs.dirty}
        variableCount={model.variables.length}
        onSelect={tabs.select}
        onClose={tabs.close}
        onAdd={tabs.add}
        onVariables={() => model.setBuilderTab("variables")}
      />
      {active.kind === "websocket" ? (
        <div className="min-h-0 flex-1 overflow-auto p-4">
          <WebSocketClient
            key={active.id}
            draft={active}
            tenantKey={tenantKey}
            values={model.values}
            onChange={(patch) => tabs.update(active.id, patch)}
            onClosed={(summary) => model.remember({ id: localId("h"), at: summary.openedAt, request: active, status: 0, label: t("PG.HISTORY_CLOSED"), durationMs: Date.now() - summary.openedAt })}
          />
        </div>
      ) : (
        <SplitPane userId={userId} top={<RequestArea model={model} onCopyCurl={copyCurl} />} bottom={bottom} />
      )}
      {model.dialog === "save" && (
        <SaveRequestDialog
          open
          initialName={active.name || active.path || active.functionId || ""}
          initialFolderId={active.folderId}
          folders={model.saved.data?.folders ?? []}
          saving={model.savedActions.saveRequest.isPending}
          onClose={() => model.setDialog(null)}
          onSave={(choice) => model.saveActive(choice).catch(() => undefined)}
        />
      )}
      {model.dialog === "curl" && <CurlImportDialog open onImport={importCurl} onClose={() => model.setDialog(null)} />}
      {model.dialog === "code" && <CodeDialog open codeFor={codeFor} hasToken={active.authMode === "bearer" && !!active.token.trim()} onClose={() => model.setDialog(null)} />}
      {model.pendingSend && <ConfirmLiveCallDialog open onConfirm={model.confirmSend} onCancel={() => model.setPendingSend(null)} />}
    </div>
  );
};
