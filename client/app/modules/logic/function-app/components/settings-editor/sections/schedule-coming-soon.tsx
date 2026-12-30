import { CalendarClock } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { clearSchedules, removeSchedule, triggersOf } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { scheduleText } from "@/modules/logic/function-app/components/settings-editor/sections/schedule-list";
import type { IFunctionSchedule, IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";
import { toSimple } from "@/modules/logic/function-app/utils/cron";

/** Schedules have no id: the cron plus which repeat of it this is ("0 2 * * *#2"). */
const keyed = (schedules: readonly IFunctionSchedule[]) => {
  const seen = new Map<string, number>();
  return schedules.map((schedule, index) => {
    const count = (seen.get(schedule.cron) ?? 0) + 1;
    seen.set(schedule.cron, count);
    return { key: `${schedule.cron}#${count}`, schedule, index };
  });
};

/**
 * "On a schedule", not released yet: the check box cannot change and the card is muted. Schedules a function already
 * has stay in its settings and are shown read-only; they can only be removed here, not changed.
 */
export const ScheduleComingSoon = ({ settings, onChange }: Readonly<{ settings: IFunctionSettings; onChange: (patch: Partial<IFunctionSettings>) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const on = triggersOf(settings).includes("schedule");
  const schedules = settings.schedules ?? [];
  const title = t("SETTINGS_TAB.SCHEDULE_TITLE");
  return (
    <section className="se-card cursor-default" data-on={on} data-disabled="true" aria-label={title}>
      <div className="se-card-head">
        <input id="se-trigger-schedule" type="checkbox" checked={on} disabled aria-disabled="true" readOnly />
        <label htmlFor="se-trigger-schedule" className="flex cursor-default flex-col">
          <span className="se-row se-label">
            <CalendarClock size={14} aria-hidden />
            <span>{title}</span>
            <span className="se-pill" data-testid="schedule-planned">{t("SETTINGS_TAB.PLANNED")}</span>
          </span>
          <span className="se-hint">{t("SETTINGS_TAB.SCHEDULE_HINT_PLANNED")}</span>
        </label>
      </div>
      {schedules.length > 0 && (
        <div className="se-field opacity-60">
          <ul className="se-list" data-testid="saved-schedules">
            {keyed(schedules).map(({ key, schedule, index }) => (
              <li key={key} className="se-row">
                <span>{scheduleText(toSimple(schedule.cron), t)}</span>
                <span className="se-mono se-hint">{schedule.cron}</span>
                <button type="button" className="se-btn" data-variant="secondary" onClick={() => onChange(removeSchedule(settings, index))}>
                  {t("SETTINGS_TAB.REMOVE_SAVED_SCHEDULE")}
                </button>
              </li>
            ))}
          </ul>
          <span className="se-hint">{t("SETTINGS_TAB.SCHEDULES_PAUSED")}</span>
          {!on && (
            <div className="se-row">
              <button type="button" className="se-btn" data-variant="secondary" onClick={() => onChange(clearSchedules(settings))}>
                {t("SETTINGS_TAB.REMOVE_ALL_SCHEDULES")}
              </button>
            </div>
          )}
        </div>
      )}
    </section>
  );
};
