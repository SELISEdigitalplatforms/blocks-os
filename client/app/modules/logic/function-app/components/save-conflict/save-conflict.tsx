import { useState } from "react";
import { AlertTriangle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { WorkspaceDiff } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import type { ISaveConflict } from "@/modules/logic/function-app/hooks/use-file-draft";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { languageOf } from "@/modules/logic/function-app/utils/workspace";

interface ISaveConflictBannerProps {
  path: string;
  conflict: ISaveConflict;
  mine: string;
  onReloadTheirs: () => void | Promise<void>;
  onKeepMine: () => Promise<boolean>;
}

/**
 * The save was stopped because the working copy changed in another tab or window while this one was editing.
 * Nothing is lost: reload the newer text, or compare both and keep this one.
 */
export const SaveConflictBanner = ({ path, conflict, mine, onReloadTheirs, onKeepMine }: ISaveConflictBannerProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [isComparing, setIsComparing] = useState(false);
  const [isSaving, setIsSaving] = useState(false);

  const keepMine = async () => {
    setIsSaving(true);
    try {
      if (await onKeepMine()) setIsComparing(false);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("SAVE_CONFLICT.FAILED") });
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <>
      <div role="alert" className="flex flex-wrap items-center gap-3 rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-sm text-warning-800">
        <AlertTriangle className="h-4 w-4 shrink-0" />
        <p className="min-w-0 flex-1">{t("SAVE_CONFLICT.MESSAGE")}</p>
        <div className="flex shrink-0 gap-2">
          <Button size="sm" variant="outline" onClick={() => onReloadTheirs()}>
            {t("SAVE_CONFLICT.RELOAD_THEIRS")}
          </Button>
          <Button size="sm" onClick={() => setIsComparing(true)}>
            {t("SAVE_CONFLICT.COMPARE")}
          </Button>
        </div>
      </div>

      <Dialog open={isComparing} onOpenChange={setIsComparing}>
        <DialogContent className="max-w-5xl">
          <DialogHeader>
            <DialogTitle>{t("SAVE_CONFLICT.COMPARE_TITLE")}</DialogTitle>
            <DialogDescription>{t("SAVE_CONFLICT.COMPARE_DESCRIPTION", { path })}</DialogDescription>
          </DialogHeader>
          <div className="grid grid-cols-2 gap-2 text-xs font-semibold text-medium-emphasis">
            <span>{t("SAVE_CONFLICT.THEIRS")}</span>
            <span>{t("SAVE_CONFLICT.MINE")}</span>
          </div>
          <div className="h-[420px] overflow-hidden rounded-md border">
            <WorkspaceDiff original={conflict.theirs} modified={mine} language={languageOf(path)} sideBySide />
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => onReloadTheirs()} disabled={isSaving}>
              {t("SAVE_CONFLICT.TAKE_THEIRS")}
            </Button>
            <Button onClick={() => keepMine()} disabled={isSaving}>
              {t("SAVE_CONFLICT.KEEP_MINE")}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
};
