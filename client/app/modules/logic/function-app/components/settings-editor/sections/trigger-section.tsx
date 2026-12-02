import type { ReactNode } from "react";
import { Copy, Globe, Zap, CalendarClock } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { useGetFunctionActions } from "@/modules/logic/actions/hooks/use-actions";
import { FUNCTION_APP_MODULE, FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";
import { useCallAddress } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { TagInput } from "@/modules/logic/function-app/components/settings-editor/controls";
import {
  routeMethodsOf,
  routePathOf,
  setWebRoute,
  toggleTrigger,
  triggersOf,
} from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { ScheduleList } from "@/modules/logic/function-app/components/settings-editor/sections/schedule-list";
import { ROUTE_METHODS, type FunctionTrigger, type IFunctionSettings, type RouteMethod } from "@/modules/logic/function-app/types/settings.types";

export interface ISettingsSectionProps {
  functionId: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

const ACTION_NAME = /^[A-Za-z0-9_.:-]{1,128}$/;

interface ITriggerCardProps {
  trigger: FunctionTrigger;
  icon: ReactNode;
  title: string;
  hint: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
  children: ReactNode;
}

/** One way to start the function: a check box, its title and hint, and its fields while on. */
const TriggerCard = ({ trigger, icon, title, hint, settings, onChange, children }: Readonly<ITriggerCardProps>) => {
  const on = triggersOf(settings).includes(trigger);
  const id = `se-trigger-${trigger}`;
  return (
    <section className="se-card" data-on={on} aria-label={title}>
      <div className="se-card-head">
        <input id={id} type="checkbox" checked={on} onChange={(event) => onChange(toggleTrigger(settings, trigger, event.target.checked))} />
        <label htmlFor={id} className="flex flex-col">
          <span className="se-row se-label">
            {icon}
            <span>{title}</span>
          </span>
          <span className="se-hint">{hint}</span>
        </label>
      </div>
      {on && children}
    </section>
  );
};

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
  const toggleMethod = (method: RouteMethod) =>
    onChange(setWebRoute(path || `/${functionId}`, methods.includes(method) ? methods.filter((item) => item !== method) : [...methods, method]));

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
      </div>
      <div className="se-field">
        <span className="se-label">{t("SETTINGS_TAB.ACCEPTS")}</span>
        <div className="se-methods">
          {ROUTE_METHODS.map((method) => (
            <button key={method} type="button" className="se-method" aria-pressed={methods.includes(method)} onClick={() => toggleMethod(method)}>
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
          value={settings.visibility === "public" ? "public" : "private"}
          onChange={(event) => onChange({ visibility: event.target.value === "public" ? "public" : "private" })}
        >
          <option value="private">{t("TRIGGER.SIGNED_IN")}</option>
          <option value="public">{t("TRIGGER.ANYONE")}</option>
        </select>
      </div>
    </>
  );
};

const EventFields = ({ settings, onChange }: Readonly<ISettingsSectionProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: options = [], isLoading } = useGetFunctionActions();
  const actions = settings.actions ?? [];
  return (
    <div className="se-field">
      <span className="se-label">{t("SETTINGS_TAB.ACTIONS")}</span>
      <TagInput
        label={t("SETTINGS_TAB.ACTIONS")}
        values={actions}
        onChange={(next) => onChange({ actions: next })}
        suggestions={options.map((option) => option.name)}
        pattern={ACTION_NAME}
        placeholder={isLoading ? t("SETTINGS_TAB.LOADING") : t("SETTINGS_TAB.ADD_ACTION")}
        removeLabel={(name) => t("TRIGGER.REMOVE", { name })}
      />
      {actions.length === 0 && <span className="se-warn">{t("TRIGGER.NO_ACTIONS")}</span>}
    </div>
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
      <TriggerCard
        trigger="action"
        icon={<Zap size={14} aria-hidden />}
        title={t("SETTINGS_TAB.EVENT_TITLE")}
        hint={t("SETTINGS_TAB.EVENT_HINT")}
        settings={settings}
        onChange={onChange}
      >
        <EventFields {...props} />
      </TriggerCard>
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
