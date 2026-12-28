import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Loader2, Square } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { useVersionInfo } from "@/modules/logic/function-app/components/deploy-dialog/use-deploy-review";
import { authorName } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useCancelDeploy, useDeployRecord } from "@/modules/logic/function-app/hooks/use-deploys";
import { deploySteps } from "@/modules/logic/function-app/utils/deploy-steps";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { formatRelativeTime } from "@/modules/logic/lib/format";
import type { IActiveDeploy, IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

type Translate = (key: string, options?: Record<string, string | number>) => string;

/** The place of a deploy in the build line ("#3"): a translation key, so each language writes it its own way. */
export const linePlace = (position: number, t: Translate): string => t("DEPLOY.LINE_PLACE", { place: position });

/** The place in line while a deploy waits for a build slot; null otherwise. */
export const waitingPlace = (record: Pick<IDeployRecord, "status" | "queuePosition"> | null | undefined, t: Translate): string | null =>
  record?.status === "queued" && record.queuePosition ? linePlace(record.queuePosition, t) : null;

/** The service lets a deploy be cancelled while it waits or builds; never while the new version is switched in. */
export const isCancellable = (record: Pick<IDeployRecord, "status" | "stage"> | null | undefined) =>
  !!record && (record.status === "queued" || record.status === "running") && (record.stage === "queued" || record.stage === "building");

/** "Waiting for a build slot (3rd in line)" while the deploy waits; nothing otherwise. */
export const WaitingNote = ({ record }: Readonly<{ record: IDeployRecord | null | undefined }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const place = waitingPlace(record, t);
  if (!place) return null;
  return (
    <output aria-live="polite" className="text-xs text-medium-emphasis" data-testid="deploy-waiting">
      {t("DEPLOY.WAITING_SLOT", { place })}
    </output>
  );
};

/**
 * Cancel of a deploy that waits or builds (manage right; the service refuses others and the message says why).
 * `inFooter`: a dialog footer button at the left, as tall as the footer's other buttons.
 */
export const CancelDeployButton = ({ record, inFooter = false }: Readonly<{ record: IDeployRecord | null | undefined; inFooter?: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const cancel = useCancelDeploy();
  const [problem, setProblem] = useState<string | null>(null);
  if (!record || !isCancellable(record)) return null;

  const onCancel = () => {
    setProblem(null);
    cancel.mutate(record.deployId, { onError: (error) => setProblem(errorInfo(error).message ?? t("DEPLOY.CANCEL_FAILED")) });
  };

  return (
    <div className={inFooter ? "flex flex-col items-start gap-1 sm:mr-auto" : "flex flex-col gap-1"}>
      <Button
        variant={inFooter ? "destructive-outline" : "outline"}
        size={inFooter ? "default" : "sm"}
        className="gap-1.5 self-start"
        disabled={cancel.isPending || cancel.isSuccess}
        onClick={onCancel}
      >
        {cancel.isPending || cancel.isSuccess ? <Loader2 className="h-4 w-4 animate-spin" /> : <Square className="h-3.5 w-3.5 fill-current" />}
        <span>{cancel.isSuccess ? t("DEPLOY.CANCELLING") : t("DEPLOY.CANCEL")}</span>
      </Button>
      {problem && (
        <p role="alert" className="text-xs text-error">
          {problem}
        </p>
      )}
    </div>
  );
};

/** Where the running deploy is, in words: its place in line, or "step 4 of 9". */
const stepText = (active: IActiveDeploy, record: IDeployRecord | null | undefined, t: Translate) => {
  const place = waitingPlace(record ?? active, t);
  if (place) return t("DEPLOY.WAITING_SLOT_INLINE", { place });
  const steps = deploySteps(record ?? { ...active, tenantId: "", updatedAt: active.createdAt, warnings: [] });
  const at = steps.findIndex((step) => step.state === "running");
  return t("DEPLOY.STEP_INDEX", { index: Math.max(0, at) + 1, total: steps.length });
};

/**
 * The 409 of a second deploy: which deploy runs (version, step, started when and by whom), with a link that opens it.
 * The service knows the user id only (`user_id`, the version's `authorId` too); the name is shown when that user wrote the version, else "someone".
 */
export const DeployBusyNotice = ({ active, onOpen }: Readonly<{ active: IActiveDeploy; onOpen: (active: IActiveDeploy) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: record } = useDeployRecord(active.deployId);
  const { commit, number } = useVersionInfo(active.commitId);
  const name = number ? `v${number}` : shortId(active.commitId);
  const who = active.requestedBy && commit?.authorId === active.requestedBy ? authorName(commit.authorEmail, t("DEPLOY.SOMEONE")) : t("DEPLOY.SOMEONE");
  const text = t(active.kind === "rollback" ? "DEPLOY.ROLLBACK_IN_PROGRESS" : "DEPLOY.IN_PROGRESS", {
    name,
    step: stepText(active, record, t),
    ago: formatRelativeTime(active.createdAt),
    who,
  });
  return (
    <div role="alert" className="flex flex-col gap-1.5 rounded-md border border-amber-200 bg-amber-50 px-3 py-2.5 text-sm text-amber-900" data-testid="deploy-busy">
      <p>{text}</p>
      <Button variant="link" size="sm" className="h-auto self-start p-0 text-sm" onClick={() => onOpen(active)}>
        {t("DEPLOY.OPEN_RUNNING")}
      </Button>
    </div>
  );
};
