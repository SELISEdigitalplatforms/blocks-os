import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ListChecks, Loader2, Undo2 } from "lucide-react";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { Badge, type BadgeProps } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { DeployDialogHost } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { LimitsLink } from "@/modules/logic/function-app/components/limits/limits-link";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDeploys, useRollback } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFollowDeploy, useLiveCatchUp } from "@/modules/logic/function-app/hooks/use-deploy-result";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { formatAbsoluteTime, formatRelativeTime } from "@/modules/logic/lib/format";

const ROWS = 8;

const STATUS_VARIANT: Record<string, NonNullable<BadgeProps["variant"]>> = {
  succeeded: "success",
  failed: "error",
  queued: "info",
  running: "info",
  superseded: "warning",
};

const isRunning = (deploy: IDeployEntry) => deploy.status === "queued" || deploy.status === "running";

const DeployRow = ({ deploy }: Readonly<{ deploy: IDeployEntry }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const openDeploy = useDeployDialog((state) => state.open);
  const kind = deploy.kind === "rollback" ? t("DASHBOARD.DEPLOY_KIND_ROLLBACK") : t("DASHBOARD.DEPLOY_KIND_DEPLOY");
  return (
    <li className="flex flex-wrap items-center gap-x-3 gap-y-1">
      <span className="min-w-20 text-sm font-medium">{kind}</span>
      <Badge variant={STATUS_VARIANT[deploy.status] ?? "outline"} className="w-fit rounded-md">
        {deploy.status}
      </Badge>
      {deploy.commitId && <span className="font-mono text-xs text-low-emphasis">{shortId(deploy.commitId)}</span>}
      {deploy.trimmed && (
        <span className="text-xs text-low-emphasis">
          {t("DEPLOY.REPORT_REMOVED")} <LimitsLink />
        </span>
      )}
      <span className="text-xs text-low-emphasis">
        {deploy.nodeVersion ? t("DASHBOARD.NODE_VERSION", { version: deploy.nodeVersion }) : ""}
      </span>
      <span className="ml-auto text-xs text-medium-emphasis" title={formatAbsoluteTime(deploy.requestedAt)}>
        {formatRelativeTime(deploy.requestedAt)}
      </span>
      <Button
        variant="ghost"
        size="sm"
        className="h-7 gap-1 px-2 text-xs"
        onClick={() => openDeploy({ deployId: deploy.deployId, commitId: deploy.commitId, readOnly: !isRunning(deploy) })}
      >
        <ListChecks className="h-3.5 w-3.5" />
        <span>{t("DEPLOY.VIEW_STEPS")}</span>
      </Button>
    </li>
  );
};

/** The Rollback button with its confirm dialog; the card shows it only when a rollback can start. */
const RollbackButton = ({ onStarted, unavailable }: Readonly<{ onStarted: (deployId: string) => void; unavailable: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [open, setOpen] = useState(false);
  const rollback = useRollback();

  const confirm = async () => {
    try {
      const entry = await rollback.mutateAsync();
      onStarted(entry.deployId);
      showSuccessToast({ description: t("DASHBOARD.ROLLBACK_STARTED") });
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DASHBOARD.ROLLBACK_FAILED") });
    } finally {
      setOpen(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <Button
        variant="outline"
        size="sm"
        className="gap-1.5"
        disabled={rollback.isPending || unavailable}
        title={unavailable ? t("DASHBOARD.ROLLBACK_UNAVAILABLE") : undefined}
        onClick={() => setOpen(true)}
      >
        {rollback.isPending ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Undo2 className="h-3.5 w-3.5" />}
        <span>{t("DASHBOARD.ROLLBACK")}</span>
      </Button>
      <ConfirmationModal
        onCancel={() => setOpen(false)}
        onConfirm={() => {
          confirm().catch(() => undefined);
        }}
        buttonState={{ confirm: { disable: rollback.isPending } }}
        data={{
          dialogTitle: t("DASHBOARD.ROLLBACK_CONFIRM_TITLE"),
          dialogSubtitle: t("DASHBOARD.ROLLBACK_CONFIRM_TEXT"),
          confirmButton: t("DASHBOARD.ROLLBACK"),
        }}
      />
    </Dialog>
  );
};

/**
 * Recent deploys and rollbacks with the Node version of each build, and Rollback while a previous version exists and no
 * deploy is running. A rollback started here is followed and recorded in OS when it succeeds; a succeeded deploy OS has
 * not recorded yet (its console was closed early) is recorded here.
 */
export const DeploysCard = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings } = useFunctionAppSettings();
  const { data: deploys, isError } = useDeploys(ROWS);
  const [rollbackId, setRollbackId] = useState<string | null>(null);
  useFollowDeploy(rollbackId);
  const items = deploys?.items ?? [];
  const running = items.some(isRunning);
  useLiveCatchUp(items, settings?.liveDeployId, !!settings && !!deploys && !running);
  const canRollback = !!settings?.previousCommitId && !running;
  // The service keeps only the last 10 deploys in full: when every deploy of the previous version is trimmed, there is nothing to return to.
  const previous = items.filter((deploy) => deploy.kind === "deploy" && deploy.status === "succeeded" && deploy.commitId === settings?.previousCommitId);
  const rollbackUnavailable = previous.length > 0 && previous.every((deploy) => deploy.canRollback === false);

  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <div className="flex items-center justify-between gap-2">
          <span className="text-base font-semibold">{t("DASHBOARD.DEPLOYS")}</span>
          {canRollback && <RollbackButton onStarted={setRollbackId} unavailable={rollbackUnavailable} />}
        </div>
        {isError && <p className="text-xs text-error">{t("DASHBOARD.DEPLOYS_FAILED")}</p>}
        {!isError && items.length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_DEPLOYS")}</p>}
        <ul className="flex flex-col gap-2">
          {items.map((deploy) => (
            <DeployRow key={deploy.deployId} deploy={deploy} />
          ))}
        </ul>
      </CardContent>
      <DeployDialogHost />
    </Card>
  );
};
