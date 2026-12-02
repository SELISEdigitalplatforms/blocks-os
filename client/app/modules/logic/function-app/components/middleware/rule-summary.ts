import type { IMiddlewareMatch } from "@/modules/logic/function-app/types/settings.types";

type Translate = (key: string, options?: Record<string, string | number>) => string;

const TRIGGER_LABEL: Record<string, string> = {
  http: "HTTP",
  action: "Action",
  schedule: "Schedule",
  queue: "Queue",
  websocket: "WebSocket",
};

const list = (values: readonly string[] | undefined) => (values ?? []).join(", ");

/** One summary part per rule: the values it holds, the key and option name of its text. */
const PARTS: { values: (match: IMiddlewareMatch) => readonly string[] | undefined; key: string; option: string; label?: Record<string, string> }[] = [
  { values: (m) => m.functions?.include, key: "MIDDLEWARE.SUM_ONLY", option: "names" },
  { values: (m) => m.tags?.any, key: "MIDDLEWARE.SUM_TAGS_ANY", option: "tags" },
  { values: (m) => m.tags?.all, key: "MIDDLEWARE.SUM_TAGS_ALL", option: "tags" },
  { values: (m) => m.tags?.none, key: "MIDDLEWARE.SUM_TAGS_NONE", option: "tags" },
  { values: (m) => m.triggers, key: "MIDDLEWARE.SUM_TRIGGERS", option: "triggers", label: TRIGGER_LABEL },
  { values: (m) => m.routes, key: "MIDDLEWARE.SUM_ROUTES", option: "routes" },
  { values: (m) => m.methods, key: "MIDDLEWARE.SUM_METHODS", option: "methods" },
  { values: (m) => (m.access?.length === 1 ? m.access : undefined), key: "MIDDLEWARE.SUM_ACCESS", option: "access" },
  { values: (m) => m.environments, key: "MIDDLEWARE.SUM_ENVIRONMENTS", option: "environments" },
  { values: (m) => [...(m.roles?.any ?? []), ...(m.roles?.all ?? [])], key: "MIDDLEWARE.SUM_ROLES", option: "roles" },
  { values: (m) => m.functions?.exclude, key: "MIDDLEWARE.SUM_NOT", option: "names" },
];

/** "Tags any orders, billing · Triggers HTTP, Action · Access private · not nightly-report", or "Any function". */
export const ruleSummary = (match: IMiddlewareMatch | undefined, t: Translate): string => {
  const parts = PARTS.flatMap((part) => {
    const values = match ? part.values(match) : undefined;
    if (!values?.length) return [];
    const shown = part.label ? values.map((value) => part.label?.[value] ?? value) : values;
    return [t(part.key, { [part.option]: list(shown) })];
  });
  return parts.length ? parts.join(" · ") : t("MIDDLEWARE.ANY_FUNCTION");
};
