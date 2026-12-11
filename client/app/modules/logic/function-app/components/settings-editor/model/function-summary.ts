import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { callerModeOf, resourceOf, type CallerMode } from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import { routeMethodsOf, routePathOf, triggersOf } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

/** One way a function starts, as the All functions list shows it: `POST /orders`, `Schedule 0 2 * * *`, `Action user.created`. */
export interface ITriggerLine {
  kind: "web" | "schedule" | "action";
  text: string;
}

/** The ways a function starts, in the order web, schedule, action. A web function without a route is called by its id. */
export const triggerLines = (id: string, settings: IFunctionSettings): ITriggerLine[] => {
  const lines: ITriggerLine[] = [];
  const triggers = triggersOf(settings);
  if (triggers.includes("http")) {
    const path = routePathOf(settings) || `/${id}`;
    const methods = routeMethodsOf(settings);
    lines.push({ kind: "web", text: `${(methods.length ? methods : ["POST"]).join(", ")} ${path}` });
  }
  if (triggers.includes("schedule")) {
    (settings.schedules ?? []).forEach((schedule) => lines.push({ kind: "schedule", text: tStatic(FUNCTION_APP_MODULE, "SETTINGS_TAB.TRIGGER_LINE_SCHEDULE", { cron: schedule.cron }) }));
  }
  if (triggers.includes("action")) {
    (settings.actions ?? []).forEach((action) => lines.push({ kind: "action", text: tStatic(FUNCTION_APP_MODULE, "SETTINGS_TAB.TRIGGER_LINE_ACTION", { name: action }) }));
  }
  return lines;
};

export interface IWhoCanCall {
  mode: CallerMode;
  /** The IAM permission of a Private function, when it has one. */
  resource?: string;
}

export const whoCanCall = (settings: IFunctionSettings): IWhoCanCall => {
  const mode = callerModeOf(settings);
  const resource = mode === "private" ? resourceOf(settings) : undefined;
  return resource ? { mode, resource } : { mode };
};

export type FunctionStatus = { kind: "ready" } | { kind: "paused" } | { kind: "not-set"; count: number };

/** Paused wins; else the number of config values and secrets it reads that are not set; else ready. */
export const statusOf = (paused: boolean, notSet: number): FunctionStatus => {
  if (paused) return { kind: "paused" };
  return notSet > 0 ? { kind: "not-set", count: notSet } : { kind: "ready" };
};
