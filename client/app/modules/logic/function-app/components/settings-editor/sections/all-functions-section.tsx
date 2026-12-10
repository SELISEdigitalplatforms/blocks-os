import { useState } from "react";
import { Check, ChevronRight, Search } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { statusOf, triggerLines, whoCanCall, type FunctionStatus, type IWhoCanCall } from "@/modules/logic/function-app/components/settings-editor/model/function-summary";
import { functionPage, useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useProjectConfig } from "@/modules/logic/function-app/hooks/use-project-config";
import { parseFunctionSettings } from "@/modules/logic/function-app/utils/settings-files";
import { functionSettingsFile } from "@/modules/logic/function-app/utils/workspace";

const CALLER_KEYS = { public: "SETTINGS_TAB.CALLER_PUBLIC", "signed-in": "SETTINGS_TAB.CALLER_SIGNED_IN", permission: "SETTINGS_TAB.CALLER_PERMISSION" } as const;

const CallerCell = ({ who }: Readonly<{ who: IWhoCanCall }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <span className="se-value">
      {t(CALLER_KEYS[who.mode])}
      {who.resource && <span className="se-mono se-hint">{` ${who.resource}`}</span>}
    </span>
  );
};

const StatusPill = ({ status }: Readonly<{ status: FunctionStatus }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (status.kind === "paused") return <span className="se-warn se-label">{t("SETTINGS_TAB.PAUSED_SHORT")}</span>;
  if (status.kind === "not-set") return <span className="se-warn se-label">{t("SETTINGS_TAB.N_NOT_SET", { count: status.count })}</span>;
  return (
    <span className="se-row se-ok">
      <Check size={13} aria-hidden />
      <span>{t("SETTINGS_TAB.READY")}</span>
    </span>
  );
};

/** Project-wide list of the functions: what starts each, who may call it and whether it is ready. A click opens its settings. */
export const AllFunctionsSection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { functions, snapshot, isLoading, isError, refetch } = useAppModel();
  const { data: appSettings } = useFunctionAppSettings();
  const project = useProjectConfig();
  const go = useSettingsNav((state) => state.go);
  const [filter, setFilter] = useState("");
  const needle = filter.trim().toLowerCase();
  const shown = functions.filter((fn) => !needle || fn.id.toLowerCase().includes(needle) || fn.name.toLowerCase().includes(needle));

  const body = () => {
    if (isLoading) return <span className="se-hint">{t("SETTINGS_TAB.LOADING")}</span>;
    if (isError) {
      return (
        <span className="se-err" role="alert">
          {t("APP_LOG.LOAD_FAILED")}{" "}
          <button type="button" className="se-btn" data-variant="secondary" onClick={() => refetch()}>
            {t("APP_LOG.RETRY")}
          </button>
        </span>
      );
    }
    if (functions.length === 0) return <span className="se-hint">{t("SETTINGS_TAB.NO_FUNCTIONS")}</span>;
    if (shown.length === 0) return <span className="se-hint">{t("SETTINGS_TAB.NO_MATCH")}</span>;
    return (
      <div className="se-table">
        <div className="se-frow" data-head="true" aria-hidden="true">
          <span>{t("SETTINGS_TAB.COL_FUNCTION")}</span>
          <span>{t("SETTINGS_TAB.COL_TRIGGER")}</span>
          <span>{t("SETTINGS_TAB.COL_WHO")}</span>
          <span>{t("SETTINGS_TAB.COL_STATUS")}</span>
          <span />
        </div>
        {shown.map((fn) => {
          const settings = parseFunctionSettings(snapshot.get(functionSettingsFile(fn.id)));
          const status = statusOf(appSettings?.pausedFunctions.includes(fn.id) ?? false, project.notSetFor(fn.id));
          return (
            <div key={fn.id} className="se-frow-wrap">
              <button type="button" className="se-frow" data-click="true" aria-label={t("SETTINGS_TAB.OPEN_FUNCTION", { name: fn.id })} onClick={() => go(functionPage(fn.id))}>
                <code className="se-mono se-value">{fn.id}</code>
                <span className="se-trigger-lines">
                  {triggerLines(fn.id, settings).map((line) => (
                    <span key={`${line.kind}:${line.text}`} className="se-mono se-value">
                      {line.text}
                    </span>
                  ))}
                </span>
                <CallerCell who={whoCanCall(settings)} />
                <StatusPill status={status} />
                <ChevronRight size={14} aria-hidden />
              </button>
            </div>
          );
        })}
      </div>
    );
  };

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.ALL_FUNCTIONS")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.ALL_FUNCTIONS_HINT")}</p>
      <div className="se-search-box max-w-md">
        <Search size={14} aria-hidden />
        <input className="se-input" type="search" value={filter} placeholder={t("SETTINGS_TAB.FILTER_FUNCTIONS")} aria-label={t("SETTINGS_TAB.FILTER_FUNCTIONS")} onChange={(event) => setFilter(event.target.value)} />
      </div>
      {body()}
    </div>
  );
};
