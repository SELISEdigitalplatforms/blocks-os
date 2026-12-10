import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkspaceChanges } from "@/modules/logic/function-app/components/settings-editor/hooks/use-workspace-changes";
import { deleteFunctionOps } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { flushDrafts } from "@/modules/logic/function-app/components/workbench/state/status-store";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { presentFiles } from "@/modules/logic/function-app/utils/workspace";

interface IDangerSectionProps {
  functionId: string;
  codePath: string;
  settingsPath: string;
  workspace: IWorkingCopy | undefined;
}

/** Danger zone: delete this function — its code and settings file in one step, after the OS confirm dialog. */
export const DangerSection = ({ functionId, codePath, settingsPath, workspace }: Readonly<IDangerSectionProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [open, setOpen] = useState(false);
  const { apply, isPending } = useWorkspaceChanges();

  const remove = async () => {
    await flushDrafts();
    const existing = new Set(presentFiles(workspace).map((file) => file.path));
    const deleted = await apply(deleteFunctionOps(codePath, settingsPath, existing));
    if (!deleted) return;
    setOpen(false);
    useEditorStore.getState().closeWhere((tab) => tab.target === codePath || tab.target === settingsPath);
    useSettingsNav.getState().go({ kind: "functions" });
  };

  return (
    <div className="se-section">
      <h2 className="se-title se-err">{t("SETTINGS_TAB.DANGER")}</h2>
      <div className="se-danger">
        <span className="flex flex-col">
          <span className="se-label">{t("SETTINGS_TAB.DELETE_TITLE")}</span>
          <span className="se-hint">{t("SETTINGS_TAB.DELETE_HINT")}</span>
        </span>
        <Dialog open={open} onOpenChange={setOpen}>
          <button type="button" className="se-btn" data-variant="danger" onClick={() => setOpen(true)}>
            {t("SETTINGS_TAB.DELETE_TITLE")}
          </button>
          <ConfirmationModal
            onCancel={() => setOpen(false)}
            onConfirm={() => {
              remove().catch(() => undefined);
            }}
            buttonState={{ confirm: { disable: isPending } }}
            data={{
              dialogTitle: t("SETTINGS_TAB.DELETE_CONFIRM_TITLE", { name: functionId }),
              dialogSubtitle: t("SETTINGS_TAB.DELETE_CONFIRM_TEXT"),
              confirmButton: t("TABLE.DELETE"),
            }}
          />
        </Dialog>
      </div>
    </div>
  );
};
