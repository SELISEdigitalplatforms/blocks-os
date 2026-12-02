import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { Segmented, TriggerCard, type ITriggerCardProps } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { ALL_DAYS, isValidCron, nextRuns, toCron, toSimple, type ISimpleSchedule, type RepeatMode } from "@/modules/logic/function-app/utils/cron";
import { withCode } from "@/modules/logic/function-app/utils/rich";
import { formatIn, formatUtc } from "@/modules/logic/function-app/utils/format";

const DAY_KEYS = ["DAYS.SUN", "DAYS.MON", "DAYS.TUE", "DAYS.WED", "DAYS.THU", "DAYS.FRI", "DAYS.SAT"];
const DEFAULT_CRON = "0 2 * * *";

const payloadText = (payload: unknown) => (payload === undefined ? "" : JSON.stringify(payload, null, 2));

const parsePayload = (text: string): { value?: unknown; ok: boolean } => {
  if (!text.trim()) return { ok: true };
  try {
    return { value: JSON.parse(text), ok: true };
  } catch {
    return { ok: false };
  }
};

const ScheduleFields = ({ simple, onChange }: { simple: ISimpleSchedule; onChange: (next: ISimpleSchedule) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (simple.mode === "cron") {
    return (
      <div className="space-y-1.5">
        <Label htmlFor="fa-cron" className="text-xs">
          {t("SCHEDULE.CRON")}
        </Label>
        <Input id="fa-cron" className="font-mono" value={simple.cron} onChange={(event) => onChange({ ...simple, cron: event.target.value })} />
        {!isValidCron(simple.cron) && <p className="text-xs text-error">{t("SCHEDULE.CRON_INVALID")}</p>}
      </div>
    );
  }
  if (simple.mode === "minutes") {
    return (
      <div className="space-y-1.5">
        <Label htmlFor="fa-every" className="text-xs">
          {t("SCHEDULE.EVERY")}
        </Label>
        <Input
          id="fa-every"
          type="number"
          min={1}
          max={59}
          className="w-32"
          value={simple.everyMinutes}
          onChange={(event) => onChange({ ...simple, everyMinutes: Number(event.target.value) })}
        />
      </div>
    );
  }
  const toggleDay = (day: number) => {
    if (simple.mode === "weekly") return onChange({ ...simple, days: [day] });
    const days = simple.days.includes(day) ? simple.days.filter((item) => item !== day) : [...simple.days, day];
    return onChange({ ...simple, days: days.length ? days : [day] });
  };
  return (
    <div className="grid gap-4 md:grid-cols-2">
      <div className="space-y-1.5">
        <Label htmlFor="fa-at" className="text-xs">
          {t("SCHEDULE.AT")}
        </Label>
        <Input id="fa-at" type="time" className="w-36" value={simple.time} onChange={(event) => onChange({ ...simple, time: event.target.value })} />
        <p className="text-xs text-medium-emphasis">{t("SCHEDULE.UTC")}</p>
      </div>
      <div className="space-y-1.5">
        <Label className="text-xs">{t("SCHEDULE.ON_DAYS")}</Label>
        <div className="flex flex-wrap gap-1.5">
          {ALL_DAYS.map((day) => (
            <button
              key={day}
              type="button"
              aria-pressed={simple.days.includes(day)}
              className={cn(
                "rounded-md border px-2 py-1 text-xs font-semibold",
                simple.days.includes(day) ? "border-primary bg-primary/10 text-primary" : "text-medium-emphasis",
              )}
              onClick={() => toggleDay(day)}
            >
              {t(DAY_KEYS[day])}
            </button>
          ))}
        </div>
      </div>
    </div>
  );
};

/** "Schedule": the first schedule of the function in simple form or plain cron (UTC), its input and the next runs. */
export const ScheduleCard = ({ settings, onChange }: ITriggerCardProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const triggers = settings.triggers ?? ["http"];
  const schedules = settings.schedules ?? [];
  const first = schedules[0] ?? { cron: DEFAULT_CRON };
  const [simple, setSimple] = useState<ISimpleSchedule>(() => toSimple(first.cron));
  const [payload, setPayload] = useState(() => payloadText(first.payload));
  const [now, setNow] = useState(() => new Date());
  const cron = toCron(simple);
  const parsed = parsePayload(payload);
  const runs = nextRuns(cron, now);

  const write = (nextSimple: ISimpleSchedule, nextPayload: string) => {
    const nextCron = toCron(nextSimple);
    const value = parsePayload(nextPayload);
    if (!isValidCron(nextCron) || !value.ok) return;
    const entry = value.value === undefined ? { cron: nextCron } : { cron: nextCron, payload: value.value };
    onChange({ schedules: [entry, ...schedules.slice(1)] });
  };

  const changeSimple = (next: ISimpleSchedule) => {
    setSimple(next);
    setNow(new Date());
    write(next, payload);
  };

  const toggle = (on: boolean) => {
    if (!on) return onChange({ triggers: triggers.filter((item) => item !== "schedule") });
    return onChange({ triggers: [...triggers, "schedule"], schedules: schedules.length ? schedules : [{ cron: DEFAULT_CRON }] });
  };

  const modes: { value: RepeatMode; label: string }[] = [
    { value: "minutes", label: t("SCHEDULE.MINUTES") },
    { value: "daily", label: t("SCHEDULE.DAILY") },
    { value: "weekly", label: t("SCHEDULE.WEEKLY") },
    { value: "cron", label: t("SCHEDULE.CRON") },
  ];

  return (
    <TriggerCard title={t("SCHEDULE.TITLE")} description={t("SCHEDULE.HINT")} enabled={triggers.includes("schedule")} onToggle={toggle}>
      <div className="space-y-1.5">
        <Label className="text-xs">{t("SCHEDULE.REPEAT")}</Label>
        <Segmented
          label={t("SCHEDULE.REPEAT")}
          value={simple.mode}
          options={modes}
          onChange={(mode) => changeSimple({ ...simple, mode, cron: mode === "cron" ? cron : simple.cron })}
        />
      </div>
      <ScheduleFields simple={simple} onChange={changeSimple} />
      <div className="space-y-1.5">
        <Label htmlFor="fa-schedule-input" className="text-xs">
          {t("SCHEDULE.INPUT")}
        </Label>
        <Textarea
          id="fa-schedule-input"
          className="min-h-[72px] font-mono text-xs"
          placeholder={t("SCHEDULE.INPUT_PLACEHOLDER")}
          value={payload}
          onChange={(event) => {
            setPayload(event.target.value);
            write(simple, event.target.value);
          }}
        />
        {!parsed.ok && <p className="text-xs text-error">{t("SCHEDULE.INPUT_INVALID")}</p>}
      </div>
      <div className="flex flex-col gap-1.5 rounded-md border bg-surface-app p-3 text-xs">
        <div className="flex items-center justify-between">
          <span className="font-semibold">{t("SCHEDULE.NEXT_RUNS")}</span>
          <code className="font-mono">{cron}</code>
        </div>
        {runs.length === 0 && <span className="text-medium-emphasis">{t("SCHEDULE.NO_RUNS")}</span>}
        {runs.map((run) => (
          <div key={run.toISOString()} className="flex justify-between gap-2">
            <span>{formatUtc(run)}</span>
            <span className="text-medium-emphasis">{formatIn(run, now.getTime())}</span>
          </div>
        ))}
      </div>
      <p className="text-xs text-medium-emphasis">{withCode(t("SCHEDULE.NO_CALLER"))}</p>
    </TriggerCard>
  );
};
