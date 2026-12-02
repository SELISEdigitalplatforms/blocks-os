import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { useDeleteFiles, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { functionPathIn, functionSettingsFile, presentFiles } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { strong, withCode } from "@/modules/logic/function-app/utils/rich";
import { renderRichText } from "@/modules/logic/lib/rich-text";

interface IDeleteFunctionDialogProps {
  functionId: string | null;
  onOpenChange: (open: boolean) => void;
  onDeleted?: () => void;
}

/** Deleting is a workspace change: the code and settings files go (marked D) and live keeps them until deploy. */
export const DeleteFunctionDialog = ({ functionId, onOpenChange, onDeleted }: IDeleteFunctionDialogProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const deleteFiles = useDeleteFiles();
  const [confirmText, setConfirmText] = useState("");
  const id = functionId ?? "";

  const close = (open: boolean) => {
    if (!open) setConfirmText("");
    onOpenChange(open);
  };

  const remove = async () => {
    if (!workspace) return;
    const existing = new Set(presentFiles(workspace).map((file) => file.path));
    const paths = [functionPathIn(workspace, id), functionSettingsFile(id)].filter((path) => existing.has(path));
    try {
      await deleteFiles.mutateAsync({ paths, expectedVersion: workspace.version });
      showSuccessToast({ description: t("DELETE.DONE", { name: id }) });
      close(false);
      onDeleted?.();
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DELETE.FAILED") });
    }
  };

  return (
    <Dialog open={!!functionId} onOpenChange={close}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>{t("DELETE.TITLE")}</DialogTitle>
          <DialogDescription>{renderRichText(t("DELETE.DESCRIPTION", { name: id }), [strong])}</DialogDescription>
        </DialogHeader>
        <div className="space-y-2">
          <Label htmlFor="fa-delete-confirm">{renderRichText(t("DELETE.TYPE_TO_CONFIRM", { name: id }), [strong])}</Label>
          <Input id="fa-delete-confirm" value={confirmText} onChange={(event) => setConfirmText(event.target.value)} placeholder={id} />
        </div>
        <p className="flex flex-wrap items-center gap-1.5 text-xs text-medium-emphasis">
          {withCode(t("DELETE.NOTE", { path: functionPathIn(workspace, id) }))}
          <ChangeMark mark="D" />
          <span>{t("DELETE.NOTE_END")}</span>
        </p>
        <DialogFooter>
          <Button variant="outline" onClick={() => close(false)} disabled={deleteFiles.isPending}>
            {t("common:CANCEL")}
          </Button>
          <Button variant="destructive" onClick={() => remove()} disabled={confirmText !== id || deleteFiles.isPending}>
            {t("DELETE.CONFIRM")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
