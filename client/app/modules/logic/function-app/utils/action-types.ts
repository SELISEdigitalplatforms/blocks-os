import { WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { parseFunctionSettings } from "@/modules/logic/function-app/utils/settings-files";
import { functionIdOfSettings } from "@/modules/logic/function-app/utils/workspace";

/**
 * Workflow actions of a workspace (`.blocks/actions.json`) and the typed `blocks-actions.d.ts` the editor shows for
 * them. MIRRORED from blocks-functions `packages/contracts/src/actions.ts` (ACTION_FIELD_TYPES, ACTION_NAME,
 * actionTypesFile): when that file changes, change this one too. The build and the service check the declaration
 * again; here an invalid entry is only left out of the types.
 */

/** Field types of an action payload. */
export const ACTION_FIELD_TYPES = ["string", "number", "boolean", "string[]", "number[]", "object", "object[]"] as const;
export type ActionFieldType = (typeof ACTION_FIELD_TYPES)[number];

/** Dotted lower-case words: `order.created`. Never starting with `fn.` (the platform adds it). */
export const ACTION_NAME = /^(?!fn\.)[a-z][a-z0-9]*(?:\.[a-z][a-z0-9-]*){0,4}$/;
const FIELD_NAME = /^[A-Za-z_]\w{0,63}$/;
const MAX_ACTIONS = 200;
const MAX_FIELDS = 50;

export interface IActionDeclaration {
  name: string;
  label?: string;
  /** Field name -> type. */
  payload: Record<string, ActionFieldType>;
}

/** Name of the generated types file in a workspace, and where the editor keeps it. */
export const ACTION_TYPES_FILE = "blocks-actions.d.ts";
export const ACTION_TYPES_URI = `file:///${ACTION_TYPES_FILE}`;

const TS_TYPES: Readonly<Record<ActionFieldType, string>> = {
  string: "string",
  number: "number",
  boolean: "boolean",
  "string[]": "string[]",
  "number[]": "number[]",
  object: "Record<string, unknown>",
  "object[]": "Array<Record<string, unknown>>",
};

const isFieldType = (value: unknown): value is ActionFieldType => (ACTION_FIELD_TYPES as readonly unknown[]).includes(value);

const payloadOf = (value: unknown): Record<string, ActionFieldType> | null => {
  if (!value || typeof value !== "object" || Array.isArray(value)) return null;
  const entries = Object.entries(value as Record<string, unknown>);
  if (entries.length > MAX_FIELDS) return null;
  const valid = entries.filter(([field, type]) => FIELD_NAME.test(field) && isFieldType(type)) as [string, ActionFieldType][];
  return valid.length === entries.length ? Object.fromEntries(valid) : null;
};

const declarationOf = (item: unknown): IActionDeclaration | null => {
  if (!item || typeof item !== "object") return null;
  const { name, label, payload } = item as { name?: unknown; label?: unknown; payload?: unknown };
  const fields = payloadOf(payload);
  if (typeof name !== "string" || name.length > 100 || !ACTION_NAME.test(name) || !fields) return null;
  return { name, ...(typeof label === "string" ? { label } : {}), payload: fields };
};

/** The valid declarations of an `actions.json` text, in order, names unique (the first wins). A broken text reads as none. */
export const parseActions = (text: string | null | undefined): IActionDeclaration[] => {
  if (!text?.trim()) return [];
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return [];
  }
  if (!Array.isArray(value)) return [];
  const seen = new Set<string>();
  return value
    .slice(0, MAX_ACTIONS)
    .map(declarationOf)
    .filter((item): item is IActionDeclaration => {
      if (!item || seen.has(item.name)) return false;
      seen.add(item.name);
      return true;
    });
};

/** Ids of the functions with the `action` trigger: the targets of `ctx.send.function`. */
export const functionTargetsOf = (snapshot: ReadonlyMap<string, string>): string[] =>
  [...snapshot.entries()]
    .flatMap(([path, content]) => {
      const id = functionIdOfSettings(path);
      const triggers: unknown = parseFunctionSettings(content).triggers;
      return id && Array.isArray(triggers) && triggers.includes("action") ? [id] : [];
    })
    .sort((a, b) => a.localeCompare(b));

const fieldsOf = (payload: IActionDeclaration["payload"]) =>
  Object.entries(payload)
    .map(([field, type]) => `${field}?: ${TS_TYPES[type]};`)
    .join(" ");

/**
 * The types file that fills the SDK's `FnWorkflowActions` and `FnFunctionTargets`, so `ctx.send.workflow.` and
 * `ctx.send.function.` list only what is declared (the same text the build adds next to the code).
 */
export const actionTypesFile = (actions: readonly IActionDeclaration[], functionTargets: readonly string[]): string =>
  [
    '// Generated from .blocks/actions.json and the functions with the "action" trigger. Do not edit.',
    "declare module '@seliseblocks/client/functions' {",
    "  interface FnWorkflowActions {",
    ...actions.map((action) => `    ${JSON.stringify(action.name)}: { ${fieldsOf(action.payload)} };`),
    "  }",
    "  interface FnFunctionTargets {",
    ...functionTargets.map((id) => `    ${JSON.stringify(id)}: Record<string, unknown>;`),
    "  }",
    "}",
    "export {};",
    "",
  ].join("\n");

/** The types file for a whole workspace snapshot. */
export const actionTypesOf = (snapshot: ReadonlyMap<string, string>): string =>
  actionTypesFile(parseActions(snapshot.get(WORKSPACE_PATHS.ACTIONS)), functionTargetsOf(snapshot));
