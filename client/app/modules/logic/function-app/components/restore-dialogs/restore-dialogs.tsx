import { useT } from "@seliseblocks/genesis-os";
import { Loader2 } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { EnvBadge, useEnvironmentName } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { useRollback } from "@/modules/logic/function-app/hooks/use-deploys";
import { useRestore, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

interface IRestoreDialogProps {
  commitId: string;
  /** One file, or null for the whole commit. */
  path: string | null;
  onClose: () => void;
}

/**
 * "Restore": a file (or the whole commit) goes back to how it was in a commit, as a new uncommitted change. A whole
 * commit replaces the working copy, so uncommitted changes are named before they are lost.
 */
export const RestoreDialog = ({ commitId, path, onClose }: IRestoreDialogProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const restore = useRestore();
  const pending = changeCount(workspace);

  const confirm = async () => {
    if (!workspace) return;
    try {
      await restore.mutateAsync({ commitId, path, expectedVersion: workspace.version });
      showSuccessToast({ description: t("RESTORE.DONE") });
      onClose();
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("RESTORE.FAILED") });
    }
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>{path ? t("RESTORE.FILE_TITLE") : t("RESTORE.COMMIT_TITLE")}</DialogTitle>
          <DialogDescription className="flex flex-wrap items-center gap-1">
            {path
              ? withCode(t("RESTORE.FILE_TEXT", { path, commit: shortId(commitId) }))
              : withCode(t("RESTORE.COMMIT_TEXT", { commit: shortId(commitId) }))}
            <ChangeMark mark="M" />
          </DialogDescription>
        </DialogHeader>
        <p className="text-sm text-medium-emphasis">{t("RESTORE.LIVE_UNTOUCHED")}</p>
        {!path && pending > 0 && (
          <p className="rounded-md border border-warning-200 bg-warning-50 px-3 py-2 text-xs text-warning-800">{t("RESTORE.REPLACES", { count: pending })}</p>
        )}
        {path && <p className="text-xs text-medium-emphasis">{t("RESTORE.KEEPS_OTHERS")}</p>}
        <DialogFooter>
          <Button variant="outline" onClick={onClose} disabled={restore.isPending}>
            {t("common:CANCEL")}
          </Button>
          <Button className="gap-1.5" onClick={() => confirm()} disabled={restore.isPending || !workspace}>
            {restore.isPending && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            {path ? t("RESTORE.FILE_CONFIRM") : t("RESTORE.COMMIT_CONFIRM")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

/** "Roll back": traffic goes back to the commit that was live before; no build. */
export const RollbackDialog = ({ liveCommit, previousCommit, onClose }: { liveCommit: string; previousCommit: string; onClose: () => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const environment = useEnvironmentName();
  const rollback = useRollback();

  const confirm = async () => {
    try {
      await rollback.mutateAsync();
      showSuccessToast({ description: t("ROLLBACK.STARTED", { commit: shortId(previousCommit) }) });
      onClose();
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("ROLLBACK.FAILED") });
    }
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>{t("ROLLBACK.TITLE", { environment, commit: shortId(previousCommit) })}</DialogTitle>
          <DialogDescription>{withCode(t("ROLLBACK.TEXT", { from: shortId(liveCommit), to: shortId(previousCommit) }))}</DialogDescription>
        </DialogHeader>
        <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-2 rounded-md border p-3 text-sm">
          <dt className="text-medium-emphasis">{t("ROLLBACK.NOW_LIVE")}</dt>
          <dd className="flex items-center gap-2">
            <code className="font-mono font-semibold">{shortId(liveCommit)}</code>
            <EnvBadge />
          </dd>
          <dt className="text-medium-emphasis">{t("ROLLBACK.AFTER")}</dt>
          <dd>
            <code className="font-mono font-semibold text-primary">{shortId(previousCommit)}</code>
          </dd>
        </dl>
        <p className="text-xs text-medium-emphasis">{t("ROLLBACK.NOTE")}</p>
        <DialogFooter>
          <Button variant="outline" onClick={onClose} disabled={rollback.isPending}>
            {t("common:CANCEL")}
          </Button>
          <Button className="gap-1.5" onClick={() => confirm()} disabled={rollback.isPending}>
            {rollback.isPending && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            {t("ROLLBACK.CONFIRM", { commit: shortId(previousCommit) })}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
