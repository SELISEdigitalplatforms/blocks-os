import { useState } from "react";
import { Plus, Trash2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  addSchedule,
  removeSchedule,
  updateSchedule,
} from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { useFnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type { IFunctionSchedule, IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";
import { ALL_DAYS, isValidCron, toCron, toSimple, type ISimpleSchedule, type RepeatMode } from "@/modules/logic/function-app/utils/cron";

type Translate = (key: string, options?: Record<string, string | number>) => string;

const DAY_KEYS = ["DAYS.SUN", "DAYS.MON", "DAYS.TUE", "DAYS.WED", "DAYS.THU", "DAYS.FRI", "DAYS.SAT"];

/** "Every day at 02:00 UTC", "Every 15 minutes", "Mon, Fri at 08:30 UTC", or "Custom". */
export const scheduleText = (simple: ISimpleSchedule, t: Translate): string => {
  if (simple.mode === "minutes") return t("SETTINGS_TAB.EVERY_MINUTES", { count: simple.everyMinutes });
  if (simple.mode === "cron") return t("SETTINGS_TAB.CUSTOM");
  if (simple.days.length === 7) return t("SETTINGS_TAB.EVERY_DAY_AT", { time: simple.time });
  const days = ALL_DAYS.filter((day) => simple.days.includes(day))
    .map((day) => t(DAY_KEYS[day]))
    .join(", ");
  return t("SETTINGS_TAB.DAYS_AT", { days, time: simple.time });
};

interface IScheduleRowProps {
  index: number;
  schedule: IFunctionSchedule;
  onChange: (next: IFunctionSchedule) => void;
  onRemove: () => void;
}

const RepeatFields = ({ simple, onChange, index }: Readonly<{ simple: ISimpleSchedule; onChange: (next: ISimpleSchedule) => void; index: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (simple.mode === "cron") {
    return (
      <input
        className="se-input se-mono"
        aria-label={t("SCHEDULE.CRON")}
        value={simple.cron}
        aria-invalid={!isValidCron(simple.cron)}
        onChange={(event) => onChange({ ...simple, cron: event.target.value })}
      />
    );
  }
  if (simple.mode === "minutes") {
    return (
      <input
        className="se-input w-24"
        type="number"
        min={1}
        max={59}
        aria-label={t("SCHEDULE.EVERY")}
        value={simple.everyMinutes}
        onChange={(event) => onChange({ ...simple, everyMinutes: Number(event.target.value) })}
      />
    );
  }
  const toggleDay = (day: number) => {
    const days = simple.days.includes(day) ? simple.days.filter((item) => item !== day) : [...simple.days, day];
    onChange({ ...simple, mode: "daily", days: days.length ? days : [day] });
  };
  return (
    <div className="se-row flex-wrap">
      <input
        className="se-input w-28"
        type="time"
        aria-label={t("SCHEDULE.AT")}
        value={simple.time}
        onChange={(event) => onChange({ ...simple, time: event.target.value })}
      />
      <span className="se-hint">{t("SCHEDULE.UTC")}</span>
      <fieldset className="se-chips m-0 border-0 p-0" aria-label={t("SCHEDULE.ON_DAYS")} id={`se-days-${index}`}>
        {ALL_DAYS.map((day) => (
          <button key={day} type="button" className="se-chip" aria-pressed={simple.days.includes(day)} onClick={() => toggleDay(day)}>
            {t(DAY_KEYS[day])}
          </button>
        ))}
      </fieldset>
    </div>
  );
};

/** One schedule: the friendly picker, the cron it writes in small text, and remove. */
const ScheduleRow = ({ index, schedule, onChange, onRemove }: Readonly<IScheduleRowProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [simple, setSimple] = useState<ISimpleSchedule>(() => toSimple(schedule.cron));
  const cron = toCron(simple);

  const change = (next: ISimpleSchedule) => {
    setSimple(next);
    const nextCron = toCron(next);
    if (isValidCron(nextCron)) onChange({ ...schedule, cron: nextCron });
  };

  const modes: { value: RepeatMode; label: string }[] = [
    { value: "daily", label: t("SETTINGS_TAB.REPEAT_DAYS") },
    { value: "minutes", label: t("SETTINGS_TAB.REPEAT_MINUTES") },
    { value: "cron", label: t("SETTINGS_TAB.CUSTOM") },
  ];

  return (
    <li className="flex flex-col gap-2 p-3">
      <div className="se-row">
        <span className="se-label flex-1">{scheduleText(simple, t)}</span>
        <code className="se-hint se-mono">{cron}</code>
        <button type="button" className="se-icon-btn" aria-label={t("SETTINGS_TAB.REMOVE_SCHEDULE")} onClick={onRemove}>
          <Trash2 size={14} aria-hidden />
        </button>
      </div>
      <div className="se-row flex-wrap">
        <select
          className="se-select w-44"
          aria-label={t("SCHEDULE.REPEAT")}
          value={simple.mode === "weekly" ? "daily" : simple.mode}
          onChange={(event) => change({ ...simple, mode: event.target.value as RepeatMode, cron })}
        >
          {modes.map((mode) => (
            <option key={mode.value} value={mode.value}>
              {mode.label}
            </option>
          ))}
        </select>
        <RepeatFields simple={simple} onChange={change} index={index} />
      </div>
      {!isValidCron(cron) && <span className="se-err">{t("SCHEDULE.CRON_INVALID")}</span>}
    </li>
  );
};

let lastKey = 0;
const newKey = () => {
  lastKey += 1;
  return lastKey;
};

/**
 * Keys of the schedule rows: schedules have no id, so each row gets one when it is shown, kept while rows are added
 * or removed here. A list changed elsewhere (other length) gets fresh keys.
 */
const useRowKeys = (count: number) => {
  const [keys, setKeys] = useState<number[]>(() => Array.from({ length: count }, newKey));
  const current = keys.length === count ? keys : Array.from({ length: count }, newKey);
  if (current !== keys) setKeys(current);
  return {
    keys: current,
    add: () => setKeys([...current, newKey()]),
    remove: (index: number) => setKeys(current.filter((_, at) => at !== index)),
  };
};

/** The schedules of a function (UTC, at most 5). */
export const ScheduleList = ({ settings, onChange }: Readonly<{ settings: IFunctionSettings; onChange: (patch: Partial<IFunctionSettings>) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const maxSchedules = useFnRules().functionLimits.maxSchedules;
  const schedules = settings.schedules ?? [];
  const rowKeys = useRowKeys(schedules.length);
  const rows = schedules.map((schedule, at) => ({ schedule, key: rowKeys.keys[at] }));
  return (
    <>
      <ul className="se-list">
        {rows.map((row, index) => (
          <ScheduleRow
            key={row.key}
            index={index}
            schedule={row.schedule}
            onChange={(next) => onChange(updateSchedule(settings, index, next))}
            onRemove={() => {
              rowKeys.remove(index);
              onChange(removeSchedule(settings, index));
            }}
          />
        ))}
      </ul>
      <div className="se-row">
        <button type="button" className="se-btn" data-variant="secondary" disabled={schedules.length >= maxSchedules} onClick={() => {
            rowKeys.add();
            onChange(addSchedule(settings));
          }}>
          <Plus size={14} aria-hidden />
          <span>{t("SETTINGS_TAB.ADD_SCHEDULE")}</span>
        </button>
        <span className="se-hint">{t("SETTINGS_TAB.MAX_SCHEDULES", { count: maxSchedules })}</span>
      </div>
    </>
  );
};
