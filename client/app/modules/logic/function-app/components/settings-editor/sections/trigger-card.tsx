import type { ReactNode } from "react";
import {
  toggleTrigger,
  triggersOf,
} from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import type {
  FunctionTrigger,
  IFunctionSettings,
} from "@/modules/logic/function-app/types/settings.types";

export interface ITriggerCardProps {
  trigger: FunctionTrigger;
  icon: ReactNode;
  title: string;
  hint: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
  /** The check box cannot be turned on (it can still be turned off). */
  disabled?: boolean;
  /** Shown under the head whether the trigger is on or off (e.g. why it cannot be turned on). */
  notice?: ReactNode;
  children: ReactNode;
}

/** One way to start the function: a check box, its title and hint, and its fields while on. */
export const TriggerCard = ({
  trigger,
  icon,
  title,
  hint,
  settings,
  onChange,
  disabled,
  notice,
  children,
}: Readonly<ITriggerCardProps>) => {
  const on = triggersOf(settings).includes(trigger);
  const locked = !!disabled && !on;
  const id = `se-trigger-${trigger}`;
  return (
    <section className="se-card" data-on={on} data-disabled={locked} aria-label={title}>
      <div className="se-card-head">
        <input
          id={id}
          type="checkbox"
          checked={on}
          disabled={locked}
          onChange={(event) => onChange(toggleTrigger(settings, trigger, event.target.checked))}
        />
        <label htmlFor={id} className="flex flex-col">
          <span className="se-row se-label">
            {icon}
            <span>{title}</span>
          </span>
          <span className="se-hint">{hint}</span>
        </label>
      </div>
      {notice}
      {on && children}
    </section>
  );
};
