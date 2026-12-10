import { Copy, Globe, CalendarClock } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import {
  FUNCTION_APP_MODULE,
  FUNCTION_CALL_PREFIX,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { useCallAddress } from "@/modules/logic/function-app/components/detail/trigger-cards";
import {
  callerModeOf,
  setCallerMode,
  type CallerMode,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import {
  routeMethodsOf,
  routePathOf,
  routeProblemOf,
  setWebRoute,
} from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { AccessRules } from "@/modules/logic/function-app/components/settings-editor/sections/access-rules";
import { EventTrigger } from "@/modules/logic/function-app/components/settings-editor/sections/event-trigger";
import { TriggerCard } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-card";
import { WhoCanCallPanel } from "@/modules/logic/function-app/components/settings-editor/who-can-call/who-can-call-panel";
import { ScheduleList } from "@/modules/logic/function-app/components/settings-editor/sections/schedule-list";
import {
  ROUTE_METHODS,
  type IFunctionSettings,
  type RouteMethod,
} from "@/modules/logic/function-app/types/settings.types";

export interface ISettingsSectionProps {
  functionId: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

const copyText = async (text: string, done: string, failed: string) => {
  try {
    await navigator.clipboard.writeText(text);
    showSuccessToast({ description: done });
  } catch {
    showErrorToast({ errors: failed });
  }
};

const WebAddressFields = ({ functionId, settings, onChange }: Readonly<ISettingsSectionProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const path = routePathOf(settings);
  const methods = routeMethodsOf(settings);
  const address = useCallAddress(path || `/${functionId}`);
  const mode = callerModeOf(settings);
  const problem = routeProblemOf(path);
  const toggleMethod = (method: RouteMethod) =>
    onChange(
      setWebRoute(
        path || `/${functionId}`,
        methods.includes(method) ? methods.filter((item) => item !== method) : [...methods, method],
      ),
    );

  return (
    <>
      <div className="se-field">
        <label htmlFor="se-route" className="se-label">
          {t("SETTINGS_TAB.ADDRESS")}
        </label>
        <span className="se-hint">{t("SETTINGS_TAB.ADDRESS_HINT")}</span>
        <div className="se-address">
          <span className="se-mono">{`…${FUNCTION_CALL_PREFIX}`}</span>
          <input
            id="se-route"
            className="se-input se-mono"
            value={path}
            placeholder={`/${functionId}`}
            aria-invalid={problem ? true : undefined}
            aria-describedby={problem ? "se-route-problem" : undefined}
            onChange={(event) => onChange(setWebRoute(event.target.value, methods))}
          />
          <button
            type="button"
            className="se-icon-btn"
            aria-label={t("SETTINGS_TAB.COPY_URL")}
            title={t("SETTINGS_TAB.COPY_URL")}
            onClick={() => copyText(address, t("TRIGGER.COPIED"), t("TRIGGER.COPY_FAILED"))}
          >
            <Copy size={14} aria-hidden />
          </button>
        </div>
        {problem && (
          <span id="se-route-problem" role="alert" className="se-hint se-err">
            {t(problem)}
          </span>
        )}
      </div>
      <div className="se-field">
        <span className="se-label">{t("SETTINGS_TAB.ACCEPTS")}</span>
        <div className="se-methods">
          {ROUTE_METHODS.map((method) => (
            <button
              key={method}
              type="button"
              className="se-method"
              aria-pressed={methods.includes(method)}
              onClick={() => toggleMethod(method)}
            >
              {method}
            </button>
          ))}
        </div>
      </div>
      <div className="se-field">
        <label htmlFor="se-visibility" className="se-label">
          {t("SETTINGS_TAB.WHO")}
        </label>
        <select
          id="se-visibility"
          className="se-select"
          value={mode}
          onChange={(event) => onChange(setCallerMode(settings, event.target.value as CallerMode, functionId))}
        >
          <option value="signed-in">{t("TRIGGER.SIGNED_IN")}</option>
          <option value="permission">{t("WHO_CAN_CALL.MODE_PERMISSION")}</option>
          <option value="public">{t("TRIGGER.ANYONE")}</option>
        </select>
        {mode === "public" && <span className="se-hint">{t("ACCESS.PUBLIC_NOTE")}</span>}
      </div>
      {mode === "signed-in" && <AccessRules settings={settings} onChange={onChange} />}
      {mode === "permission" && <WhoCanCallPanel functionId={functionId} settings={settings} onChange={onChange} />}
    </>
  );
};

/** Trigger: how the function starts — a web address, something that happens in Blocks, or a schedule. */
export const TriggerSection = (props: Readonly<ISettingsSectionProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { settings, onChange } = props;
  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.TRIGGER")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.TRIGGER_HINT")}</p>
      <TriggerCard
        trigger="http"
        icon={<Globe size={14} aria-hidden />}
        title={t("SETTINGS_TAB.WEB_TITLE")}
        hint={t("SETTINGS_TAB.WEB_HINT")}
        settings={settings}
        onChange={onChange}
      >
        <WebAddressFields {...props} />
      </TriggerCard>
      <EventTrigger settings={settings} onChange={onChange} />
      <TriggerCard
        trigger="schedule"
        icon={<CalendarClock size={14} aria-hidden />}
        title={t("SETTINGS_TAB.SCHEDULE_TITLE")}
        hint={t("SETTINGS_TAB.SCHEDULE_HINT")}
        settings={settings}
        onChange={onChange}
      >
        <ScheduleList settings={settings} onChange={onChange} />
      </TriggerCard>
    </div>
  );
};
