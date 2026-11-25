"use client";

import { Loader2 } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { useT } from "@seliseblocks/genesis-os/i18n";

type DeleteRecordDialogProps = {
  open: boolean;
  /** True while the DELETE is pending: both buttons are disabled and the dialog can't be dismissed. */
  isDeleting: boolean;
  onCancel: () => void;
  onConfirm: () => void;
  /** Moves focus back to the row's "⋯" (or the table) once the dialog has closed. */
  onCloseAutoFocus?: (event: Event) => void;
};

/** Confirms a soft delete: the record is archived, leaves the list and can't be restored from the console. */
export function DeleteRecordDialog({
  open,
  isDeleting,
  onCancel,
  onConfirm,
  onCloseAutoFocus,
}: Readonly<DeleteRecordDialogProps>) {
  const { t } = useT("data.gateway.schema");

  return (
    <Dialog open={open} onOpenChange={(next) => !next && !isDeleting && onCancel()}>
      <DialogContent
        className="max-w-md rounded-sm border border-border/40"
        onCloseAutoFocus={onCloseAutoFocus}
        onEscapeKeyDown={(event) => isDeleting && event.preventDefault()}
        onInteractOutside={(event) => isDeleting && event.preventDefault()}
      >
        <DialogHeader>
          <DialogTitle className="text-left text-sm font-semibold text-foreground">
            {t("DELETE_RECORD_DIALOG.TITLE")}
          </DialogTitle>
          <DialogDescription className="text-left text-sm text-muted-foreground">
            {t("DELETE_RECORD_DIALOG.DESCRIPTION")}
          </DialogDescription>
        </DialogHeader>
        <DialogFooter className="gap-2">
          <Button
            variant="outline"
            size="sm"
            className="text-muted-foreground hover:text-foreground"
            disabled={isDeleting}
            onClick={onCancel}
          >
            {t("DELETE_RECORD_DIALOG.CANCEL")}
          </Button>
          <Button
            variant="destructive"
            size="sm"
            disabled={isDeleting}
            aria-busy={isDeleting}
            onClick={onConfirm}
          >
            {isDeleting && <Loader2 className="mr-1 h-4 w-4 animate-spin" aria-hidden="true" />}
            {t("DELETE_RECORD_DIALOG.DELETE")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
