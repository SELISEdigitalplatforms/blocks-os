import { Link } from "react-router";
import { ExternalLink, Zap } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { useGetFunctionActions } from "@/modules/logic/actions/hooks/use-actions";
import type { IActionOption } from "@/modules/logic/actions/types/actions.type";
import {
  FUNCTION_APP_MODULE,
  OS_ACTIONS_PATH,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { ChipPicker } from "@/modules/logic/function-app/components/settings-editor/chip-picker";
import { TriggerCard } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-card";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

interface IEventTriggerProps {
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

/** The builder takes at most 100 action names per function. */
const MAX_ACTIONS = 100;

type ActionsQuery = ReturnType<typeof useGetFunctionActions>;

/** Why the card cannot be turned on yet: loading, could not load, or no action has the Function switch on. */
const ActionsNotice = ({ query }: Readonly<{ query: ActionsQuery }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  if (query.isLoading) return <p className="se-hint">{t("SETTINGS_TAB.LOADING")}</p>;
  if (query.isError) {
    return (
      <div className="se-row flex-wrap">
        <span className="se-err">{t("TRIGGER.ACTIONS_FAILED")}</span>
        <button
          type="button"
          className="se-btn"
          data-variant="secondary"
          onClick={() => {
            query.refetch().catch(() => undefined);
          }}
        >
          {t("TRIGGER.TRY_AGAIN")}
        </button>
      </div>
    );
  }
  if ((query.data ?? []).length > 0) return null;
  return (
    <div className="se-row flex-wrap">
      <span className="se-hint">{t("TRIGGER.NO_ACTIONS_YET")}</span>
      <Link to={scoped(OS_ACTIONS_PATH)} className="se-link se-row w-fit">
        <span>{t("TRIGGER.OPEN_ACTIONS")}</span>
        <ExternalLink size={12} aria-hidden />
      </Link>
    </div>
  );
};

const toOption = (action: IActionOption) => ({
  value: action.name,
  label: action.label || action.name,
});

/**
 * "When something happens": runs on Blocks actions that have the Function switch on. It can be turned on only when
 * at least one such action exists, and only listed actions can be picked; a saved name that no longer exists shows
 * as "Not found" so it can be removed.
 */
export const EventTrigger = ({ settings, onChange }: Readonly<IEventTriggerProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const query = useGetFunctionActions();
  const options = (query.data ?? []).map(toOption);
  const actions = settings.actions ?? [];
  return (
    <TriggerCard
      trigger="action"
      icon={<Zap size={14} aria-hidden />}
      title={t("SETTINGS_TAB.EVENT_TITLE")}
      hint={t("SETTINGS_TAB.EVENT_HINT")}
      settings={settings}
      onChange={onChange}
      disabled={options.length === 0}
      notice={<ActionsNotice query={query} />}
    >
      <div className="se-field">
        <span className="se-label">{t("SETTINGS_TAB.ACTIONS")}</span>
        <ChipPicker
          label={t("SETTINGS_TAB.ACTIONS")}
          addLabel={t("SETTINGS_TAB.ADD_ACTION")}
          values={actions}
          options={options}
          onChange={(next) => onChange({ actions: next })}
          markMissing
          isLoading={query.isLoading}
          isError={query.isError}
          disabled={options.length === 0}
          max={MAX_ACTIONS}
        />
        {actions.length === 0 && <span className="se-warn">{t("TRIGGER.NO_ACTIONS")}</span>}
      </div>
    </TriggerCard>
  );
};
