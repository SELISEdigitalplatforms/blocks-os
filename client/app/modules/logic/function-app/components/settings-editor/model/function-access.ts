import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

/** "Who can call it": anyone (Public), or callers who hold the function's IAM permission (Private). */
export type CallerMode = "public" | "private";

export const callerModeOf = (settings: IFunctionSettings): CallerMode => (settings.visibility === "public" ? "public" : "private");

/**
 * What a Private function's settings hold: `resource` (its IAM permission, also the old `fn::<id>::call`), `legacy-rules`
 * (the old role / permission lists, moved by the migration) or `none` (no permission yet).
 */
export type PrivateKind = "resource" | "legacy-rules" | "none";

const hasItems = (value: unknown) => Array.isArray(value) && value.length > 0;

export const privateKindOf = (settings: IFunctionSettings): PrivateKind => {
  const access = settings.access;
  if (typeof access?.resource === "string" && access.resource.length > 0) return "resource";
  return hasItems(access?.roles) || hasItems(access?.permissions) ? "legacy-rules" : "none";
};

/** The saved permission of a Private function, or undefined. */
export const resourceOf = (settings: IFunctionSettings): string | undefined =>
  privateKindOf(settings) === "resource" ? settings.access?.resource : undefined;

/**
 * Public keeps the permission name (`access: { resource }`) so Private can reuse it; the runtime ignores it while
 * public. Old role / permission rules go: the save check refuses them on a public function.
 */
export const setPublic = (settings: IFunctionSettings): Partial<IFunctionSettings> => {
  const resource = resourceOf(settings);
  return { visibility: "public", access: resource ? { resource } : undefined };
};

/** Private with its permission (replaces any old rules: the build refuses both together). */
export const setPrivateResource = (resource: string): Partial<IFunctionSettings> => ({ visibility: "private", access: { resource } });
