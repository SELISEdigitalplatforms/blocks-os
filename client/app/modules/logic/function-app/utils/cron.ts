/**
 * Schedules of a function: 5-field cron in UTC (the build contract). The Trigger tab edits the simple forms
 * (every N minutes, daily at a time on some days, weekly) and keeps any other text as plain cron.
 */

export type RepeatMode = "minutes" | "daily" | "weekly" | "cron";

export interface ISimpleSchedule {
  mode: RepeatMode;
  everyMinutes: number;
  /** HH:MM, UTC. */
  time: string;
  /** 0 = Sunday … 6 = Saturday. */
  days: number[];
  cron: string;
}

export const ALL_DAYS = [1, 2, 3, 4, 5, 6, 0];

const TIME = /^([01]\d|2[0-3]):([0-5]\d)$/;
const EVERY = /^\*\/(\d{1,2}) \* \* \* \*$/;
const AT = /^(\d{1,2}) (\d{1,2}) \* \* (\S+)$/;

const pad = (value: number) => String(value).padStart(2, "0");

const parseDays = (field: string): number[] | null => {
  if (field === "*") return ALL_DAYS;
  const days = expandField(field, 0, 7);
  return days ? [...new Set(days.map((day) => day % 7))] : null;
};

/** Reads a cron text into the simple form when it is one; anything else stays "cron". */
export const toSimple = (cron: string): ISimpleSchedule => {
  const text = cron.trim().replaceAll(/\s+/g, " ");
  const base: ISimpleSchedule = { mode: "cron", everyMinutes: 15, time: "02:00", days: ALL_DAYS, cron: text };
  const every = EVERY.exec(text);
  if (every) return { ...base, mode: "minutes", everyMinutes: Number(every[1]) };
  const at = AT.exec(text);
  if (!at || Number(at[1]) > 59 || Number(at[2]) > 23) return base;
  const days = parseDays(at[3]);
  if (!days) return base;
  const time = `${pad(Number(at[2]))}:${pad(Number(at[1]))}`;
  return { ...base, mode: days.length === 1 ? "weekly" : "daily", time, days };
};

const dayField = (days: readonly number[]) => {
  const unique = [...new Set(days)].sort((a, b) => a - b);
  if (unique.length === 0 || unique.length === 7) return "*";
  const isRun = unique.every((day, index) => index === 0 || day === unique[index - 1] + 1);
  return isRun && unique.length > 2 ? `${unique[0]}-${unique.at(-1)}` : unique.join(",");
};

/** The cron text of a simple form. */
export const toCron = (schedule: ISimpleSchedule): string => {
  if (schedule.mode === "cron") return schedule.cron.trim();
  if (schedule.mode === "minutes") return `*/${Math.min(59, Math.max(1, Math.round(schedule.everyMinutes)))} * * * *`;
  const match = TIME.exec(schedule.time) ?? TIME.exec("02:00");
  const [hour, minute] = [Number(match?.[1] ?? 2), Number(match?.[2] ?? 0)];
  const days = schedule.mode === "weekly" ? schedule.days.slice(0, 1) : schedule.days;
  return `${minute} ${hour} * * ${dayField(days)}`;
};

/** One cron field as the numbers it allows, or null when it is not valid. */
export function expandField(field: string, min: number, max: number): number[] | null {
  const values = new Set<number>();
  for (const part of field.split(",")) {
    const span = parsePart(part, min, max);
    if (!span) return null;
    for (let value = span.from; value <= span.to; value += span.step) values.add(value);
  }
  return [...values].sort((a, b) => a - b);
}

/** One comma part: `*`, `n`, `a-b`, each with an optional `/step`. */
const parsePart = (part: string, min: number, max: number): { from: number; to: number; step: number } | null => {
  const [range, stepText] = part.split("/");
  const step = stepText === undefined ? 1 : Number(stepText);
  if (!Number.isInteger(step) || step < 1) return null;
  if (range === "*") return { from: min, to: max, step };
  const [a, b] = range.split("-").map(Number);
  if (!Number.isInteger(a) || (b !== undefined && !Number.isInteger(b))) return null;
  const openEnd = stepText === undefined ? a : max;
  const to = b ?? openEnd;
  return a < min || to > max || a > to ? null : { from: a, to, step };
};

interface IParsedCron {
  minutes: number[];
  hours: number[];
  daysOfMonth: number[];
  months: number[];
  daysOfWeek: number[];
  domRestricted: boolean;
  dowRestricted: boolean;
}

export const parseCron = (cron: string): IParsedCron | null => {
  const fields = cron.trim().split(/\s+/);
  if (fields.length !== 5) return null;
  const [minutes, hours, daysOfMonth, months, daysOfWeek] = [
    expandField(fields[0], 0, 59),
    expandField(fields[1], 0, 23),
    expandField(fields[2], 1, 31),
    expandField(fields[3], 1, 12),
    expandField(fields[4], 0, 7),
  ];
  if (!minutes || !hours || !daysOfMonth || !months || !daysOfWeek) return null;
  return {
    minutes,
    hours,
    daysOfMonth,
    months,
    daysOfWeek: [...new Set(daysOfWeek.map((day) => day % 7))],
    domRestricted: fields[2] !== "*",
    dowRestricted: fields[4] !== "*",
  };
};

const dayMatches = (cron: IParsedCron, date: Date) => {
  if (!cron.months.includes(date.getUTCMonth() + 1)) return false;
  const dom = cron.daysOfMonth.includes(date.getUTCDate());
  const dow = cron.daysOfWeek.includes(date.getUTCDay());
  // Standard cron: when both are restricted, either one matching is enough.
  if (cron.domRestricted && cron.dowRestricted) return dom || dow;
  return dom && dow;
};

const DAY_MS = 86_400_000;

/** The next run times (UTC) after `from`, or [] for an invalid cron. Looks at most a year ahead. */
export const nextRuns = (cronText: string, from: Date, count = 4): Date[] => {
  const cron = parseCron(cronText);
  if (!cron) return [];
  const runs: Date[] = [];
  const start = Date.UTC(from.getUTCFullYear(), from.getUTCMonth(), from.getUTCDate());
  for (let day = 0; day <= 366 && runs.length < count; day += 1) {
    const date = new Date(start + day * DAY_MS);
    if (!dayMatches(cron, date)) continue;
    for (const hour of cron.hours) {
      for (const minute of cron.minutes) {
        const at = new Date(start + day * DAY_MS + hour * 3_600_000 + minute * 60_000);
        if (at > from && runs.length < count) runs.push(at);
      }
    }
  }
  return runs;
};

export const isValidCron = (cron: string) => parseCron(cron) !== null;
