import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeList } from "@/modules/logic/function-app/components/change-list/change-list";
import { useDiscard, useWorkspace, useWorkspaceDiff } from "@/modules/logic/function-app/hooks/use-workspace";
import { changedFiles } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

/** "Discard changes?": the whole working copy goes back to the last commit. */
export const DiscardDialog = ({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const { data: diff } = useWorkspaceDiff(null, null, { enabled: open });
  const discard = useDiscard();
  const files = changedFiles(workspace);

  const confirm = async () => {
    try {
      await discard.mutateAsync();
      showSuccessToast({ description: t("DISCARD.DONE") });
      onOpenChange(false);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DISCARD.FAILED") });
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>{t("DISCARD.TITLE")}</DialogTitle>
          <DialogDescription>
            {withCode(t("DISCARD.DESCRIPTION", { count: files.length, commit: shortId(workspace?.baseCommitId) || "—" }))}
          </DialogDescription>
        </DialogHeader>
        <ChangeList files={files} conflicts={workspace?.conflicts ?? []} diff={diff} discard />
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)} disabled={discard.isPending}>
            {t("common:CANCEL")}
          </Button>
          <Button variant="destructive" onClick={() => confirm()} disabled={discard.isPending || files.length === 0}>
            {t("DISCARD.CONFIRM", { count: files.length })}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
