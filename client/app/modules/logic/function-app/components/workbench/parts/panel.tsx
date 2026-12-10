import type { CSSProperties } from "react";
import { ChevronDown, ChevronUp, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { usePanelTabs } from "@/modules/logic/function-app/components/workbench/extensions";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

/** The bottom panel: registered tabs (RUNS, LOGS, PROBLEMS, TIMELINE …), maximize and close. */
export const Panel = ({ style }: Readonly<{ style?: CSSProperties }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const tabs = usePanelTabs();
  const { activePanelTab, setActivePanelTab, panelMaximized, setPanelMaximized } = useWorkbenchUi();
  const update = useWorkbenchPrefs((state) => state.update);
  const active = tabs.find((tab) => tab.id === activePanelTab) ?? tabs[0];
  const Content = active?.component;
  const sizeLabel = panelMaximized ? t("WORKBENCH.PANEL_RESTORE") : t("WORKBENCH.PANEL_MAXIMIZE");

  return (
    <section className="wb-panel" data-maximized={panelMaximized} style={style} aria-label={t("WORKBENCH.PANEL")}>
      <div className="wb-panel-head">
        <div className="flex items-center" role="tablist">
          {tabs.map((tab) => (
            <button
              key={tab.id}
              type="button"
              role="tab"
              className="wb-panel-tab"
              aria-selected={tab.id === active?.id}
              onClick={() => setActivePanelTab(tab.id)}
            >
              {t(tab.titleKey)}
            </button>
          ))}
        </div>
        <div className="wb-acts">
          <button type="button" className="wb-icon-btn" title={sizeLabel} aria-label={sizeLabel} onClick={() => setPanelMaximized(!panelMaximized)}>
            {panelMaximized ? <ChevronDown className="h-4 w-4" /> : <ChevronUp className="h-4 w-4" />}
          </button>
          <button
            type="button"
            className="wb-icon-btn"
            title={t("WORKBENCH.PANEL_CLOSE")}
            aria-label={t("WORKBENCH.PANEL_CLOSE")}
            onClick={(event) => {
              // Keep focus inside the workbench, or Ctrl+J cannot bring the panel back.
              event.currentTarget.closest<HTMLElement>(".wb")?.focus();
              setPanelMaximized(false);
              update({ panelHidden: true });
            }}
          >
            <X className="h-4 w-4" />
          </button>
        </div>
      </div>
      <div className="wb-panel-body" role="tabpanel">
        {Content && <Content />}
      </div>
    </section>
  );
};
