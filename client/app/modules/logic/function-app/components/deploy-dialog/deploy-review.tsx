import { Link } from "react-router";
import { AlertTriangle, Info, Loader2, Rocket } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { useSystemOnlyReason } from "@blocks-idp/iam/hooks/use-grant-scope";
import { Button } from "@/components/ui-kits/button/button";
import { DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { runCommand, useHasCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { formatRelativeTime } from "@/modules/logic/lib/format";
import { markOf } from "@/modules/logic/function-app/utils/workspace";
import { authorName, versionBadge } from "@/modules/logic/function-app/components/scm/scm-logic";
import { showVersions } from "@/modules/logic/function-app/components/scm/scm-open";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";
import { useDeployReview } from "@/modules/logic/function-app/components/deploy-dialog/use-deploy-review";
import { useDeployAccessCheck, type IDeployAccessCheck } from "@/modules/logic/function-app/components/deploy-dialog/use-deploy-access-check";
import { DeployBusyNotice } from "@/modules/logic/function-app/components/deploy-dialog/deploy-queue";
import type { IActiveDeploy } from "@/modules/logic/function-app/types/function-app.types";
import type { IMissingValue } from "@/modules/logic/function-app/components/scm/scm.types";
import { OS_NOTIFICATION_PATH, type INotificationWarning, type NotificationProblem } from "@/modules/logic/function-app/utils/notify-scan";

/** Command another part of the workbench registers to open the config and secrets settings. */
export const OPEN_CONFIG_COMMAND = "functions.openConfig";

const MARK_CLASS: Record<string, string> = {
  A: "bg-emerald-50 text-success",
  M: "bg-warning-50 text-warning-800",
  D: "bg-red-50 text-red-700",
};

const MissingValues = ({ missing }: Readonly<{ missing: IMissingValue[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const canFix = useHasCommand(OPEN_CONFIG_COMMAND);
  const names = missing.map((item) => t(item.kind === "secret" ? "SCM.VALUE_SECRET" : "SCM.VALUE_CONFIG", { name: item.name })).join(", ");
  return (
    <div className="flex gap-2 rounded-md border border-warning-200 bg-warning-50 px-3 py-2.5 text-sm text-warning-800">
      <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
      <p>
        <strong>{t("SCM.NOT_SET", { count: missing.length })}</strong> <span>{names}. </span>
        <span>{t("SCM.NOT_SET_HINT")}</span>
        {canFix && (
          <button type="button" className="ml-1 font-semibold text-primary hover:underline" onClick={() => runCommand(OPEN_CONFIG_COMMAND, missing)}>
            {t("SCM.FIX")}
          </button>
        )}
      </p>
    </div>
  );
};

const NOTIFY_PROBLEM_KEY: Record<NotificationProblem, string> = {
  unknown: "SCM.NOTIFY_UNKNOWN",
  "built-in": "SCM.NOTIFY_BUILT_IN",
  disabled: "SCM.NOTIFY_DISABLED",
};

/** Names the version sends with `ctx.notify` that will not send (a warning: the deploy still goes on). */
const NotificationWarnings = ({ warnings, onClose }: Readonly<{ warnings: INotificationWarning[]; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <div className="flex gap-2 rounded-md border border-warning-200 bg-warning-50 px-3 py-2.5 text-sm text-warning-800" data-testid="notify-warnings">
      <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
      <div className="flex flex-col gap-1">
        <strong>{t("SCM.NOTIFY_TITLE", { count: warnings.length })}</strong>
        <ul className="flex flex-col gap-0.5">
          {warnings.map((item) => (
            <li key={item.name}>
              <code>{item.name}</code>: {t(NOTIFY_PROBLEM_KEY[item.problem])}
            </li>
          ))}
        </ul>
        <Link to={scoped(OS_NOTIFICATION_PATH)} className="w-fit font-semibold text-primary hover:underline" onClick={onClose}>
          {t("SCM.NOTIFY_OPEN")}
        </Link>
      </div>
    </div>
  );
};

/** Private functions whose permission IAM lacks (deploy blocked, link to their Trigger), and removed functions. */
const AccessCheck = ({ check, onClose }: Readonly<{ check: IDeployAccessCheck; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const noRights = useSystemOnlyReason() !== undefined;
  const openTrigger = (functionId: string) => {
    onClose();
    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, { functionId });
  };
  return (
    <>
      {check.missing.length > 0 && (
        <div role="alert" className="flex flex-col gap-1 rounded-md border border-red-200 bg-red-50 px-3 py-2.5 text-sm text-red-800" data-testid="permission-missing">
          {check.missing.map((functionId) => (
            <p key={functionId}>
              <span>{t("DEPLOY.PERMISSION_MISSING", { name: functionId })} </span>
              <button type="button" className="font-semibold text-primary hover:underline" onClick={() => openTrigger(functionId)}>
                {t("DEPLOY.OPEN_TRIGGER")}
              </button>
            </p>
          ))}
          {noRights && <p data-testid="permission-no-rights">{t("WHO_CAN_CALL.NO_RIGHTS")}</p>}
        </div>
      )}
      {check.checkFailed && <p className="text-sm text-warning-800">{t("DEPLOY.PERMISSION_CHECK_FAILED")}</p>}
      {check.removed.length > 0 && (
        <div className="flex flex-col gap-1 rounded-md border border-blue-200 bg-blue-50 px-3 py-2.5 text-sm text-blue-800" data-testid="permission-removed">
          {check.removed.map((functionId) => (
            <p key={functionId}>{t("DEPLOY.FUNCTION_REMOVED", { name: functionId })}</p>
          ))}
        </div>
      )}
    </>
  );
};

interface IDeployReviewProps {
  commitId: string | null;
  onCommitChange: (commitId: string) => void;
  onDeploy: () => void;
  onClose: () => void;
  isStarting: boolean;
  startError: string | null;
  /** The deploy that blocked this one (409 FN_DEPLOY_IN_PROGRESS), with a way to open it. */
  busy?: IActiveDeploy | null;
  onOpenRunning?: (active: IActiveDeploy) => void;
}

/** Step 1 of a deploy: pick a saved version, see what goes live, unsaved changes and values that are not set. */
export const DeployReview = ({ commitId, onCommitChange, onDeploy, onClose, isStarting, startError, busy = null, onOpenRunning = () => undefined }: Readonly<IDeployReviewProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const askForMessage = useScmStore((state) => state.askForMessage);
  const review = useDeployReview(commitId);
  const access = useDeployAccessCheck(commitId, review.liveId);
  const blocked = access.missing.length > 0;
  const number = commitId ? review.numbers.get(commitId) : undefined;

  const saveFirst = () => {
    onClose();
    showVersions();
    askForMessage();
  };

  const versionPicker = () => {
    if (review.isLoading) return <p className="text-sm text-medium-emphasis">{t("SCM.LOADING")}</p>;
    if (review.isError) return <p className="text-sm text-error">{t("SCM.LOAD_FAILED")}</p>;
    if (review.versions.length === 0) return <p className="text-sm text-medium-emphasis">{t("SCM.NOTHING_SAVED")}</p>;
    return (
      <Select value={commitId ?? undefined} onValueChange={onCommitChange}>
        <SelectTrigger className="gap-2 text-left [&>span]:min-w-0 [&>span]:break-all" aria-label={t("SCM.VERSION_TO_DEPLOY")}>
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          {review.versions.map((version, index) => (
            <SelectItem key={version.id} value={version.id} className="max-w-[min(36rem,90vw)] break-all">
              {t(index === 0 ? "SCM.VERSION_OPTION_LATEST" : "SCM.VERSION_OPTION", {
                number: review.numbers.get(version.id) ?? "",
                message: version.message || t("SCM.NO_DESCRIPTION"),
              })}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
    );
  };

  return (
    <>
      <DialogHeader>
        <DialogTitle>{t("SCM.DEPLOY_TITLE")}</DialogTitle>
        <DialogDescription>{t("SCM.DEPLOY_TEXT")}</DialogDescription>
      </DialogHeader>

      <div className="flex flex-col gap-1.5">
        <p className="text-sm font-medium">{t("SCM.VERSION_TO_DEPLOY")}</p>
        {versionPicker()}
      </div>

      {review.sinceLive.length > 0 && (
        <div className="flex flex-col gap-1.5">
          <p className="text-sm font-medium">{review.liveId ? t("SCM.NEW_SINCE_LIVE") : t("SCM.FIRST_DEPLOY")}</p>
          <ul className="divide-y rounded-md border text-sm">
            {review.sinceLive.map((version) => (
              <li key={version.id} className="flex items-center gap-3 px-3 py-2">
                <span className="font-semibold text-primary">v{review.numbers.get(version.id)}</span>
                <span className="min-w-0 flex-1 truncate">{version.message || t("SCM.NO_DESCRIPTION")}</span>
                {versionBadge(version.id, { deployedCommitId: review.liveId, previousCommitId: null }) === "live" && (
                  <span className="rounded-sm bg-emerald-50 px-1.5 text-xs font-semibold text-success">{t("SCM.LIVE")}</span>
                )}
                <span className="shrink-0 text-xs text-medium-emphasis">
                  {authorName(version.authorEmail, version.authorId)} · {formatRelativeTime(version.createdAt)}
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}

      {review.files.length > 0 && (
        <div className="flex flex-col gap-1.5">
          <p className="text-sm font-medium">{t("SCM.FILES_IN", { number: number ?? "", count: review.files.length })}</p>
          <ul className="max-h-40 divide-y overflow-auto rounded-md border font-mono text-xs">
            {review.files.map((file) => {
              const mark = markOf(file, []) ?? "M";
              return (
                <li key={file.path} className="flex items-center gap-3 px-3 py-2">
                  <span className={`grid h-4 w-4 place-items-center rounded-sm text-[10px] font-bold ${MARK_CLASS[mark] ?? ""}`}>{mark}</span>
                  <span className="min-w-0 truncate">{file.path}</span>
                </li>
              );
            })}
          </ul>
        </div>
      )}

      {review.unsaved > 0 && (
        <div className="flex gap-2 rounded-md border border-blue-200 bg-blue-50 px-3 py-2.5 text-sm text-blue-800">
          <Info className="mt-0.5 h-4 w-4 shrink-0" />
          <p>
            <span>{t("SCM.UNSAVED_NOTE", { count: review.unsaved })} </span>
            <button type="button" className="font-semibold text-primary hover:underline" onClick={saveFirst}>
              {t("SCM.SAVE_FIRST")}
            </button>
          </p>
        </div>
      )}

      {review.missing.length > 0 && <MissingValues missing={review.missing} />}

      {review.notifications.length > 0 && <NotificationWarnings warnings={review.notifications} onClose={onClose} />}

      <AccessCheck check={access} onClose={onClose} />

      {busy && <DeployBusyNotice active={busy} onOpen={onOpenRunning} />}

      {startError && (
        <p role="alert" className="rounded-md border border-red-200 bg-red-50 px-3 py-2.5 text-sm text-red-800">
          {startError}
        </p>
      )}

      <DialogFooter>
        <Button variant="outline" onClick={onClose}>
          {t("common:CANCEL")}
        </Button>
        <Button className="gap-1.5" disabled={!commitId || isStarting || blocked} onClick={onDeploy}>
          {isStarting ? <Loader2 className="h-4 w-4 animate-spin" /> : <Rocket className="h-4 w-4" />}
          <span>{startError || busy ? t("SCM.DEPLOY_AGAIN") : t("SCM.DEPLOY_VERSION", { number: number ?? "" })}</span>
        </Button>
      </DialogFooter>
    </>
  );
};
