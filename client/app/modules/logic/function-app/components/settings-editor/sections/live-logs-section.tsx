import { useEffect } from "react";
import { PanelBottomOpen } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { showLogs } from "@/modules/logic/function-app/components/app-log/app-log-request";

/**
 * Project page "Live logs": the app's log of every function lives in the bottom panel's Logs tab. Opening this page
 * opens that tab (unfiltered); the button opens it again.
 */
export const LiveLogsSection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  useEffect(() => showLogs(""), []);

  return (
    <div className="se-section">
      <h2 className="se-title">{t("LIVE_LOGS.TITLE")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.LOGS_PANEL_HINT")}</p>
      <div className="se-row">
        <button type="button" className="se-btn" onClick={() => showLogs("")}>
          <PanelBottomOpen size={13} aria-hidden />
          <span>{t("SETTINGS_TAB.OPEN_LOGS_PANEL")}</span>
        </button>
      </div>
      <p className="se-hint">{t("SETTINGS_TAB.LOGS_PANEL_NOTE")}</p>
    </div>
  );
};
