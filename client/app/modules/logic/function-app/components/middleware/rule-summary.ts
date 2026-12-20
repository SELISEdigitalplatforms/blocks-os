import type { IMiddlewareMatch } from "@/modules/logic/function-app/types/settings.types";

type Translate = (key: string, options?: Record<string, string | number>) => string;

/** How a middleware picks its functions: every function, a list of functions, or by tags. */
export type AppliesMode = "all" | "picked" | "tags";

const tagsOf = (match: IMiddlewareMatch | undefined) => [...(match?.tags?.any ?? []), ...(match?.tags?.all ?? [])];

export const appliesMode = (match: IMiddlewareMatch | undefined): AppliesMode => {
  if (match?.functions?.include !== undefined) return "picked";
  if (tagsOf(match).length > 0) return "tags";
  return "all";
};

/** "every function", "tags orders, billing", "create-order, get-order", each with "· except x" when some are left out. */
export const ruleSummary = (match: IMiddlewareMatch | undefined, t: Translate): string => {
  const mode = appliesMode(match);
  const parts = [t("SETTINGS_TAB.APPLIES_ALL")];
  if (mode === "picked") parts[0] = (match?.functions?.include ?? []).join(", ") || t("SETTINGS_TAB.APPLIES_NONE");
  if (mode === "tags") parts[0] = t("SETTINGS_TAB.APPLIES_TAGS", { tags: tagsOf(match).join(", ") });
  const except = match?.functions?.exclude ?? [];
  if (except.length > 0) parts.push(t("SETTINGS_TAB.APPLIES_EXCEPT", { names: except.join(", ") }));
  return parts.join(" · ");
};
