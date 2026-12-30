import { useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { usePlaygroundRunner, type IRunState } from "@/modules/logic/function-app/hooks/use-playground-runner";
import { usePlaygroundTabs } from "@/modules/logic/function-app/hooks/use-playground-tabs";
import { useSavedRequestActions, useSavedRequests } from "@/modules/logic/function-app/hooks/use-saved-requests";
import { useWorkspaceDiff } from "@/modules/logic/function-app/hooks/use-workspace";
import { snapshotOf } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import type { BuilderTab } from "@/modules/logic/function-app/pages/playground-page/request/request-builder";
import { draftTexts } from "@/modules/logic/function-app/utils/playground/build-call";
import { deployedFunctions, draftOfEntry, type ICollectionEntry, type IDeployedFunction } from "@/modules/logic/function-app/utils/playground/collections";
import { addHistory, loadHistory, saveHistory, type IHistoryEntry } from "@/modules/logic/function-app/utils/playground/history";
import { changesData, localId, newDraft, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import { isLiveCallConfirmed, rememberLiveCallConfirmed } from "@/modules/logic/function-app/utils/playground/prefs";
import { toSavedInput } from "@/modules/logic/function-app/utils/playground/saved";
import { loadVariables, missingVariables, saveVariables, variableValues, type IPlaygroundVariable } from "@/modules/logic/function-app/utils/playground/variables";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/** History label of a run that has no HTTP status. */
const historyLabel = (state: IRunState) => {
  if (state.phase === "failed") return "failed";
  return state.answer ? "" : "done";
};

/** All state and actions of the Playground page (the view only renders). */
export const usePlaygroundPage = ({ tenantKey, userId, initial }: { tenantKey: string; userId: string | null; initial: IRequestDraft | null }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const settings = useFunctionAppSettings();
  const deployedCommitId = settings.data?.deployedCommitId ?? null;
  const deployed = useWorkspaceDiff("", deployedCommitId, { enabled: !!deployedCommitId });
  const functions = useMemo(() => (deployedCommitId ? deployedFunctions(snapshotOf(deployed.data)) : []), [deployed.data, deployedCommitId]);
  const saved = useSavedRequests();
  const savedActions = useSavedRequestActions();
  const tabs = usePlaygroundTabs(initial);
  const [variables, setVariables] = useState<IPlaygroundVariable[]>(() => loadVariables(tenantKey, userId));
  const [history, setHistory] = useState<IHistoryEntry[]>(() => loadHistory(tenantKey, userId));
  const [builderTab, setBuilderTab] = useState<BuilderTab>("params");
  const [pendingSend, setPendingSend] = useState<IRequestDraft | null>(null);
  const [dialog, setDialog] = useState<"save" | "code" | "curl" | null>(null);
  const values = useMemo(() => variableValues(variables), [variables]);

  const remember = (entry: IHistoryEntry) =>
    setHistory((current) => {
      const next = addHistory(current, entry);
      saveHistory(tenantKey, userId, next);
      return next;
    });

  const runner = usePlaygroundRunner({
    tenantKey,
    values,
    onFinished: (state) =>
      remember({ id: localId("h"), at: state.sentAt, request: state.request, status: state.answer?.status ?? 0, label: historyLabel(state), durationMs: state.answer?.durationMs ?? 0 }),
  });

  const active = tabs.active;
  const fnOf = (draft: IRequestDraft): IDeployedFunction | undefined => functions.find((fn) => fn.id === draft.functionId);
  const missing = missingVariables(draftTexts(active), values);

  const changeVariables = (next: IPlaygroundVariable[]) => {
    setVariables(next);
    saveVariables(tenantKey, userId, next);
  };

  /** Sends now, or asks first when the call can change data (unless the viewer said not to ask this session). */
  const send = (draft: IRequestDraft) => {
    if (!tenantKey) return; // no project selected: the project key would be empty
    if (changesData(draft) && !isLiveCallConfirmed(tenantKey)) {
      setPendingSend(draft);
      return;
    }
    runner.run(draft).catch(() => undefined);
  };

  const confirmSend = (rememberChoice: boolean) => {
    if (rememberChoice) rememberLiveCallConfirmed(tenantKey);
    const draft = pendingSend;
    setPendingSend(null);
    if (draft) runner.run(draft).catch(() => undefined);
  };

  const openEntry = (fn: IDeployedFunction, entry: ICollectionEntry) => {
    const draft = tabs.open(draftOfEntry(fn, entry));
    setBuilderTab(draft.kind === "http" && draft.bodyMode !== "none" ? "body" : "params");
    return draft;
  };

  const runSchedule = (fn: IDeployedFunction, entry: ICollectionEntry) => send(openEntry(fn, entry));

  const loadHistoryEntry = (entry: IHistoryEntry) => tabs.open(newDraft({ ...entry.request, id: localId("tab"), savedId: null, savedVersion: null }));

  const reportError = (error: unknown) => showErrorToast({ errors: errorInfo(error).message ?? t("PG.SAVE_FAILED") });

  const saveActive = async (choice: { name: string; folderId: string | null }) => {
    const draft = active;
    try {
      const savedRequest = await savedActions.saveRequest.mutateAsync({ id: draft.savedId, input: toSavedInput(draft, choice.name, choice.folderId), version: draft.savedVersion });
      tabs.markSaved(draft.id, { name: choice.name, folderId: choice.folderId, savedId: savedRequest.id, savedVersion: savedRequest.version });
      setDialog(null);
      showSuccessToast({ description: t("PG.SAVED") });
    } catch (error) {
      reportError(error);
    }
  };

  return {
    t,
    tenantKey,
    settings,
    deployedCommitId,
    deployed,
    functions,
    saved,
    savedActions,
    tabs,
    active,
    runner,
    variables,
    changeVariables,
    values,
    missing,
    history,
    remember,
    builderTab,
    setBuilderTab,
    pendingSend,
    setPendingSend,
    confirmSend,
    dialog,
    setDialog,
    fnOf,
    send,
    openEntry,
    runSchedule,
    loadHistoryEntry,
    saveActive,
    reportError,
  };
};

export type PlaygroundPageModel = ReturnType<typeof usePlaygroundPage>;
