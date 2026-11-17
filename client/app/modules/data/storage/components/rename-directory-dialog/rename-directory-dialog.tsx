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
import { useUpdateDmsDirectory } from "@/modules/data/storage/hooks/use-dms";
import { DmsDirectoryItem } from "@/modules/data/storage/models/dms.model";
import { LoaderCircle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";

export interface RenameDirectoryDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  directory: DmsDirectoryItem | null;
  onDone?: () => void;
}

/**
 * Renames a directory. The body endpoint reuses the generic directory update, which
 * accepts a new name; only the name is edited here, the description is preserved.
 */
export function RenameDirectoryDialog({
  open,
  onOpenChange,
  directory,
  onDone,
}: Readonly<RenameDirectoryDialogProps>) {
  const { t } = useT("data.storage");
  const [name, setName] = useState(directory?.name ?? "");
  // Reset the field whenever a different directory is passed in.
  const [prevDirectory, setPrevDirectory] = useState(directory);
  if (directory !== prevDirectory) {
    setPrevDirectory(directory);
    setName(directory?.name ?? "");
  }
  const updateDirectory = useUpdateDmsDirectory();


  if (!directory) return null;

  const trimmed = name.trim();
  const unchanged = trimmed === directory.name;
  const canSubmit = trimmed.length > 0 && !unchanged && !updateDirectory.isPending;

  const handleSubmit = async () => {
    if (!canSubmit) return;

    try {
      await updateDirectory.mutateAsync({ directoryId: directory.itemId, name: trimmed });

      showSuccessToast({ description: t("RENAME_DIRECTORY_DIALOG.RENAMED_TO_TRIMMED", { trimmed }) });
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
          <DialogTitle>{t("RENAME_DIRECTORY_DIALOG.RENAME_DIRECTORY")}</DialogTitle>
        </DialogHeader>

        <Input
          value={name}
          autoFocus
          disabled={updateDirectory.isPending}
          onChange={(e) => setName(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter") {
              e.preventDefault();
              handleSubmit();
            }
          }}
          placeholder={t("RENAME_DIRECTORY_DIALOG.DIRECTORY_NAME")}
        />

        {updateDirectory.isPending ? (
          <div
            role="status"
            aria-live="polite"
            className="flex items-center gap-2 rounded-md bg-muted px-3 py-2 text-sm text-muted-foreground"
          >
            <LoaderCircle className="h-4 w-4 animate-spin" aria-hidden="true" />
            {t("RENAME_DIRECTORY_DIALOG.RENAMING_DIRECTORY")}
          </div>
        ) : null}

        <DialogFooter className="gap-2 sm:gap-2">
          <DialogClose asChild>
            <Button variant="outline" size="sm" disabled={updateDirectory.isPending}>
              {t("common:CANCEL")}
            </Button>
          </DialogClose>
          <Button size="sm" onClick={handleSubmit} disabled={!canSubmit}>
            {updateDirectory.isPending ? t("RENAME_DIRECTORY_DIALOG.RENAMING") : t("common:SAVE")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
