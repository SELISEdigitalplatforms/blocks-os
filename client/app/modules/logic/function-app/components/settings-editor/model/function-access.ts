import type {
  AccessCombine,
  AccessMatch,
  FunctionAccess,
  IFunctionAccessRules,
  IFunctionSettings,
} from "@/modules/logic/function-app/types/settings.types";

/** Same limits as the save check (OS WorkspaceAccessRules): at most 50 names per list, 128 characters each. */
export const MAX_ACCESS_ITEMS = 50;
export const MAX_ACCESS_CHARS = 128;

export interface IAccessView {
  roles: string[];
  permissions: string[];
  roleMatch: AccessMatch;
  permissionMatch: AccessMatch;
  combine: AccessCombine;
}

const listOf = (value: unknown): string[] =>
  Array.isArray(value) ? value.filter((item): item is string => typeof item === "string") : [];

/** The access rules with their defaults: no lists, any of each, OR between them. */
export const accessOf = (settings: IFunctionSettings): IAccessView => ({
  roles: listOf(settings.access?.roles),
  permissions: listOf(settings.access?.permissions),
  roleMatch: settings.access?.roleMatch === "all" ? "all" : "any",
  permissionMatch: settings.access?.permissionMatch === "all" ? "all" : "any",
  combine: settings.access?.combine === "and" ? "and" : "or",
});

/** Trimmed, no blanks, no repeats, no over-long names, at most 50. */
export const cleanAccessList = (values: readonly string[]): string[] =>
  [...new Set(values.map((value) => value.trim()))]
    .filter((value) => value.length > 0 && value.length <= MAX_ACCESS_CHARS)
    .slice(0, MAX_ACCESS_ITEMS);

/**
 * Changes the access rules. With both lists empty the `access` key is left out of the file (no rule = any signed-in
 * caller); otherwise the lists and the three choices are written.
 */
export const setAccess = (
  settings: IFunctionSettings,
  change: Partial<IAccessView>,
): Partial<IFunctionSettings> => {
  const next = { ...accessOf(settings), ...change };
  const roles = cleanAccessList(next.roles);
  const permissions = cleanAccessList(next.permissions);
  if (roles.length === 0 && permissions.length === 0) return { access: undefined };
  const access: IFunctionAccessRules = {
    roles,
    permissions,
    roleMatch: next.roleMatch,
    permissionMatch: next.permissionMatch,
    combine: next.combine,
  };
  return { access };
};

/** "Anyone" removes the access rules: they apply only to signed-in callers, and the save check refuses them there. */
export const setVisibility = (visibility: FunctionAccess): Partial<IFunctionSettings> =>
  visibility === "public" ? { visibility, access: undefined } : { visibility };

/** Same limit as the build contract (`ACCESS_LIMITS.maxResourceLength`). */
export const MAX_RESOURCE_CHARS = 256;

/** "Who can call it": anyone, any signed-in user (optionally with role / permission rules), or users with an IAM permission. */
export type CallerMode = "public" | "signed-in" | "permission";

export const callerModeOf = (settings: IFunctionSettings): CallerMode => {
  if (settings.visibility === "public") return "public";
  return typeof settings.access?.resource === "string" ? "permission" : "signed-in";
};

/** The resource first offered for a function: `Service::Controller::Action` like Blocks endpoints. */
export const defaultResource = (functionId: string) => `fn::${functionId}::call`;

/**
 * Changes the caller mode. A permission replaces the role / permission rules (the build refuses both together); leaving
 * the permission mode removes it.
 */
export const setCallerMode = (settings: IFunctionSettings, mode: CallerMode, functionId: string): Partial<IFunctionSettings> => {
  if (mode === "public") return setVisibility("public");
  if (mode === "permission") {
    const resource = settings.access?.resource ?? defaultResource(functionId);
    return { visibility: "private", access: { resource } };
  }
  return callerModeOf(settings) === "permission" ? { visibility: "private", access: undefined } : { visibility: "private" };
};

/** Why a resource cannot be saved (same rule as the save check), or null. */
export const resourceProblem = (value: string): "blank" | "long" | "upper" | null => {
  if (value.trim().length === 0) return "blank";
  if (value.length > MAX_RESOURCE_CHARS) return "long";
  // IAM lowercases resources on edit and the door matches exactly.
  return value === value.toLowerCase() ? null : "upper";
};

type Translate = (key: string, options?: Record<string, string | number>) => string;

const CLAUSE_KEYS = {
  role: { one: "ACCESS.ONE_ROLE", any: "ACCESS.ANY_ROLES", all: "ACCESS.ALL_ROLES" },
  permission: {
    one: "ACCESS.ONE_PERMISSION",
    any: "ACCESS.ANY_PERMISSIONS",
    all: "ACCESS.ALL_PERMISSIONS",
  },
} as const;

const clause = (
  kind: "role" | "permission",
  names: readonly string[],
  match: AccessMatch,
  t: Translate,
) => {
  const keys = CLAUSE_KEYS[kind];
  if (names.length === 1) return t(keys.one, { value: names[0] });
  return t(keys[match], { values: names.join(", ") });
};

/** The one-line summary under the rules ("Callers must hold any of the roles admin, editor."). */
export const describeAccess = (
  view: IAccessView,
  labelOf: (value: string) => string,
  t: Translate,
): string => {
  const roles = view.roles.length
    ? clause("role", view.roles.map(labelOf), view.roleMatch, t)
    : null;
  const permissions = view.permissions.length
    ? clause("permission", view.permissions.map(labelOf), view.permissionMatch, t)
    : null;
  if (roles && permissions) {
    const key = view.combine === "and" ? "ACCESS.MUST_HOLD_AND" : "ACCESS.MUST_HOLD_OR";
    return t(key, { roles, permissions });
  }
  const single = roles ?? permissions;
  return single ? t("ACCESS.MUST_HOLD", { clause: single }) : t("ACCESS.NO_LIMIT");
};
