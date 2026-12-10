import { CalendarClock } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { triggersOf } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { scheduleText } from "@/modules/logic/function-app/components/settings-editor/sections/schedule-list";
import type { IFunctionSchedule, IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";
import { toSimple } from "@/modules/logic/function-app/utils/cron";

/** Schedules have no id: the cron plus which repeat of it this is ("0 2 * * *#2"). */
const keyed = (schedules: readonly IFunctionSchedule[]) => {
  const seen = new Map<string, number>();
  return schedules.map((schedule) => {
    const count = (seen.get(schedule.cron) ?? 0) + 1;
    seen.set(schedule.cron, count);
    return { key: `${schedule.cron}#${count}`, schedule };
  });
};

/**
 * "On a schedule", not released yet: the check box cannot change and the card is muted. Schedules a function already
 * has stay in its settings and are shown read-only (never deleted here).
 */
export const ScheduleComingSoon = ({ settings }: Readonly<{ settings: IFunctionSettings }>) => {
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
            <span className="se-pill" data-testid="schedule-coming-soon">{t("SETTINGS_TAB.COMING_SOON")}</span>
          </span>
          <span className="se-hint">{t("SETTINGS_TAB.SCHEDULE_HINT_SOON")}</span>
        </label>
      </div>
      {schedules.length > 0 && (
        <div className="se-field opacity-60">
          <ul className="se-list" data-testid="saved-schedules">
            {keyed(schedules).map(({ key, schedule }) => (
              <li key={key} className="se-row">
                <span>{scheduleText(toSimple(schedule.cron), t)}</span>
                <span className="se-mono se-hint">{schedule.cron}</span>
              </li>
            ))}
          </ul>
          <span className="se-hint">{t("SETTINGS_TAB.SCHEDULES_PAUSED")}</span>
        </div>
      )}
    </section>
  );
};
