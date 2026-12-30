import { useEffect, useRef } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ToastAction } from "@/components/ui-kits/toaster/toast";
import { toast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { versionNumbers } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { useRecordDeployResult } from "@/modules/logic/function-app/hooks/use-deploy-result";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import { deployProblems } from "@/modules/logic/function-app/utils/deploy-steps";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";

const WATCHING_KEY = "fn-deploy-watching";
const ANNOUNCED_KEY = "fn-deploy-announced";
const KEEP_IDS = 50;

const isRunning = (item: IDeployEntry) => item.status === "queued" || item.status === "running";

const readIds = (key: string): string[] => {
  try {
    const value: unknown = JSON.parse(sessionStorage.getItem(key) ?? "[]");
    return Array.isArray(value) ? value.filter((id): id is string => typeof id === "string") : [];
  } catch {
    return [];
  }
};

const writeIds = (key: string, ids: Set<string>) => {
  try {
    sessionStorage.setItem(key, JSON.stringify([...ids].slice(-KEEP_IDS)));
  } catch {
    // Storage blocked: the memory in this page still stops a second toast.
  }
};

/** Why a deploy failed, as the dialog says it: the first problem's message, else its code; null when unknown. */
const failureReason = async (item: IDeployEntry): Promise<string | null> => {
  try {
    const problem = deployProblems(await functionBeService.getDeploy(item.deployId))[0];
    if (problem?.message) return problem.message;
  } catch {
    // The record could not be read: the list's own error code is the next best text.
  }
  return item.errorCode;
};

/**
 * Tells the user how a deploy ended when the deploy dialog is closed (it shows the result itself while open). It
 * remembers the deploys it saw running and the ones it announced (this tab's session), so each is announced once,
 * also when the user left the Functions page and came back after it ended. A succeeded deploy is recorded in OS here
 * too: the dialog that would do it may be closed.
 */
export const DeployWatcher = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: deploys } = useDeploys(10);
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const open = useDeployDialog((state) => state.open);
  const dialogOpen = useDeployDialog((state) => state.request !== null);
  const record = useRecordDeployResult();
  const watching = useRef<Set<string>>(new Set(readIds(WATCHING_KEY)));
  const announced = useRef<Set<string>>(new Set(readIds(ANNOUNCED_KEY)));

  // The latest values for the one-shot announcement.
  const latest = useRef({ t, open, record, versions });
  useEffect(() => {
    latest.current = { t, open, record, versions };
  });

  useEffect(() => {
    const items = deploys?.items ?? [];
    const seenRunning = items.filter(isRunning).filter((item) => !watching.current.has(item.deployId));
    if (seenRunning.length) {
      seenRunning.forEach((item) => watching.current.add(item.deployId));
      writeIds(WATCHING_KEY, watching.current);
    }

    const ended = items.filter((item) => !isRunning(item) && watching.current.has(item.deployId) && !announced.current.has(item.deployId));
    if (!ended.length) return;
    ended.forEach((item) => announced.current.add(item.deployId));
    writeIds(ANNOUNCED_KEY, announced.current);

    for (const item of ended) {
      if (item.status === "succeeded") latest.current.record(item).catch(() => undefined);
      if (!dialogOpen) announce(item, latest.current).catch(() => undefined);
    }
  }, [deploys, dialogOpen]);

  return null;
};

interface IAnnounceContext {
  t: ReturnType<typeof useT>["t"];
  open: ReturnType<typeof useDeployDialog.getState>["open"];
  versions: ReturnType<typeof useVersions>["data"];
}

const announce = async (item: IDeployEntry, { t, open, versions }: IAnnounceContext) => {
  const number = item.commitId ? versionNumbers(versions?.items ?? [], versions?.totalCount ?? 0).get(item.commitId) : null;
  const name = number ? `v${number}` : shortId(item.commitId);
  const show = () => open({ deployId: item.deployId, commitId: item.commitId });
  const action = (label: string) => (
    <ToastAction altText={label} onClick={show}>
      {label}
    </ToastAction>
  );

  if (item.status === "succeeded") {
    toast({
      variant: "success",
      title: t(item.kind === "rollback" ? "DEPLOY.TOAST_ROLLBACK_DONE" : "DEPLOY.TOAST_DONE", { name }),
      action: action(t("DEPLOY.TOAST_VIEW")),
    });
  } else if (item.status === "superseded" || item.status === "cancelled") {
    toast({ variant: "info", title: t("DEPLOY.TOAST_CANCELLED"), action: action(t("DEPLOY.TOAST_VIEW")) });
  } else {
    const reason = await failureReason(item);
    toast({
      variant: "destructive",
      title: t("DEPLOY.TOAST_FAILED"),
      description: reason ?? t("DEPLOY.TOAST_FAILED_NO_REASON"),
      action: action(t("DEPLOY.TOAST_DETAILS")),
    });
  }
};
