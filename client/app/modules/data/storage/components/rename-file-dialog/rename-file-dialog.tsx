"use client";

import { useState } from "react";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
  DialogFooter,
  DialogClose,
} from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { useRenameFile } from "@/modules/data/storage/hooks/use-dms";
import { DmsFileItem } from "@/modules/data/storage/models/dms.model";
import { LoaderCircle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";

export interface RenameFileDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  file: DmsFileItem | null;
  onDone?: () => void;
}

export function RenameFileDialog({
  open,
  onOpenChange,
  file,
  onDone,
}: Readonly<RenameFileDialogProps>) {
  const { t } = useT("data.storage");
  const [name, setName] = useState(file?.name ?? "");
  // Reset the field whenever a different file is passed in.
  const [prevFile, setPrevFile] = useState(file);
  if (file !== prevFile) {
    setPrevFile(file);
    setName(file?.name ?? "");
  }
  const renameFile = useRenameFile();


  if (!file) return null;

  const trimmed = name.trim();
  const unchanged = trimmed === file.name;
  const canSubmit = trimmed.length > 0 && !unchanged && !renameFile.isPending;

  const handleSubmit = async () => {
    if (!canSubmit) return;

    try {
      await renameFile.mutateAsync({ fileId: file.itemId, name: trimmed });

      showSuccessToast({ description: t("RENAME_FILE_DIALOG.RENAMED_TO_TRIMMED", { trimmed }) });
      onOpenChange(false);
      onDone?.();
    } catch (err: unknown) {
      showErrorToast({
        errors: isErrorWithErrors(err)
          ? err.errors
          : err instanceof Error
            ? err.message
            : String(err),
      });
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-sm">
        <DialogHeader>
          <DialogTitle>{t("RENAME_FILE_DIALOG.RENAME_FILE")}</DialogTitle>
        </DialogHeader>

        <Input
          value={name}
          autoFocus
          disabled={renameFile.isPending}
          onChange={(e) => setName(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter") {
              e.preventDefault();
              handleSubmit();
            }
          }}
          placeholder={t("RENAME_FILE_DIALOG.FILE_NAME")}
        />

        {renameFile.isPending ? (
          <div
            role="status"
            aria-live="polite"
            className="flex items-center gap-2 rounded-md bg-muted px-3 py-2 text-sm text-muted-foreground"
          >
            <LoaderCircle className="h-4 w-4 animate-spin" aria-hidden="true" />
            {t("RENAME_FILE_DIALOG.RENAMING_FILE")}
          </div>
        ) : null}

        <DialogFooter className="gap-2 sm:gap-2">
          <DialogClose asChild>
            <Button variant="outline" size="sm" disabled={renameFile.isPending}>
              {t("common:CANCEL")}
            </Button>
          </DialogClose>
          <Button size="sm" onClick={handleSubmit} disabled={!canSubmit}>
            {renameFile.isPending ? t("RENAME_FILE_DIALOG.RENAMING") : t("common:SAVE")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
