import { useState } from "react";
import { Loader2, Pause, Play } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useSetFunctionPaused } from "@/modules/logic/function-app/components/settings-editor/hooks/use-function-pause";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/** Pause or resume this one function (it answers 503 while paused). Pausing asks first; resuming does not. */
export const PauseSection = ({ functionId }: Readonly<{ functionId: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings, isError } = useFunctionAppSettings();
  const setPaused = useSetFunctionPaused();
  const [open, setOpen] = useState(false);
  const isPaused = settings?.pausedFunctions.includes(functionId) ?? false;

  const change = async (paused: boolean) => {
    try {
      await setPaused.mutateAsync({ functionId, paused });
      setOpen(false);
    } catch (error) {
      setOpen(false);
      showErrorToast({ errors: errorInfo(error).message ?? t("SETTINGS_TAB.PAUSE_FAILED") });
    }
  };

  const icon = () => {
    if (setPaused.isPending) return <Loader2 size={14} className="animate-spin" aria-hidden />;
    return isPaused ? <Play size={14} aria-hidden /> : <Pause size={14} aria-hidden />;
  };

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.PAUSE")}</h2>
      <div className="se-card" data-on={isPaused}>
        <div className="se-row justify-between gap-3">
          <span className="flex flex-col">
            <span className="se-label">
              {isPaused ? t("SETTINGS_TAB.PAUSED_TITLE") : t("SETTINGS_TAB.PAUSE_TITLE")}
            </span>
            <span className="se-hint">
              {isError ? t("SETTINGS_TAB.PAUSE_LOAD_FAILED") : t("SETTINGS_TAB.PAUSE_HINT")}
            </span>
          </span>
          <Dialog open={open} onOpenChange={setOpen}>
            <button
              type="button"
              className="se-btn"
              disabled={!settings || setPaused.isPending}
              onClick={() => (isPaused ? change(false) : setOpen(true))}
            >
              {icon()}
              <span>
                {isPaused ? t("SETTINGS_TAB.RESUME_FUNCTION") : t("SETTINGS_TAB.PAUSE_FUNCTION")}
              </span>
            </button>
            <ConfirmationModal
              onCancel={() => setOpen(false)}
              onConfirm={() => {
                change(true).catch(() => undefined);
              }}
              buttonState={{ confirm: { disable: setPaused.isPending } }}
              data={{
                dialogTitle: t("SETTINGS_TAB.PAUSE_CONFIRM_TITLE", { name: functionId }),
                dialogSubtitle: t("SETTINGS_TAB.PAUSE_CONFIRM_TEXT"),
                confirmButton: t("SETTINGS_TAB.PAUSE_FUNCTION"),
              }}
            />
          </Dialog>
        </div>
      </div>
    </div>
  );
};
