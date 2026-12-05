import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Loader2, Undo2 } from "lucide-react";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { Badge, type BadgeProps } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDeploys, useRollback } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { formatAbsoluteTime, formatRelativeTime } from "@/modules/logic/functions/utils/format";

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
  const kind = deploy.kind === "rollback" ? t("DASHBOARD.DEPLOY_KIND_ROLLBACK") : t("DASHBOARD.DEPLOY_KIND_DEPLOY");
  return (
    <li className="flex flex-wrap items-center gap-x-3 gap-y-1">
      <span className="min-w-20 text-sm font-medium">{kind}</span>
      <Badge variant={STATUS_VARIANT[deploy.status] ?? "outline"} className="w-fit rounded-md">
        {deploy.status}
      </Badge>
      {deploy.commitId && <span className="font-mono text-xs text-low-emphasis">{shortId(deploy.commitId)}</span>}
      <span className="text-xs text-low-emphasis">
        {deploy.nodeVersion ? t("DASHBOARD.NODE_VERSION", { version: deploy.nodeVersion }) : ""}
      </span>
      <span className="ml-auto text-xs text-medium-emphasis" title={formatAbsoluteTime(deploy.requestedAt)}>
        {formatRelativeTime(deploy.requestedAt)}
      </span>
    </li>
  );
};

/** The Rollback button with its confirm dialog; the card shows it only when a rollback can start. */
const RollbackButton = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [open, setOpen] = useState(false);
  const rollback = useRollback();

  const confirm = async () => {
    try {
      await rollback.mutateAsync();
      showSuccessToast({ description: t("DASHBOARD.ROLLBACK_STARTED") });
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DASHBOARD.ROLLBACK_FAILED") });
    } finally {
      setOpen(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <Button variant="outline" size="sm" className="gap-1.5" disabled={rollback.isPending} onClick={() => setOpen(true)}>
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

/** Recent deploys and rollbacks with the Node version of each build, and Rollback while a previous version exists and no deploy is running. */
export const DeploysCard = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings } = useFunctionAppSettings();
  const { data: deploys, isError } = useDeploys(ROWS);
  const items = deploys?.items ?? [];
  const canRollback = !!settings?.previousCommitId && !items.some(isRunning);

  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <div className="flex items-center justify-between gap-2">
          <span className="text-base font-semibold">{t("DASHBOARD.DEPLOYS")}</span>
          {canRollback && <RollbackButton />}
        </div>
        {isError && <p className="text-xs text-error">{t("DASHBOARD.DEPLOYS_FAILED")}</p>}
        {!isError && items.length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_DEPLOYS")}</p>}
        <ul className="flex flex-col gap-2">
          {items.map((deploy) => (
            <DeployRow key={deploy.deployId} deploy={deploy} />
          ))}
        </ul>
      </CardContent>
    </Card>
  );
};
