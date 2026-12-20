import { WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { fnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type { IFnRules } from "@/modules/logic/function-app/types/fn-rules.types";
import { functionIdOf } from "@/modules/logic/function-app/utils/workspace";

/**
 * Workflow actions of a workspace (`.blocks/actions.json`) and the typed `blocks-actions.d.ts` the editor shows for
 * them. The name, field and size rules are the service's (`actions` of `GET /manage/rules`); the types file is made
 * like the build makes it (blocks-functions contracts `actionTypesFile`). The build and the service check the
 * declaration again; here an invalid entry is only left out of the types.
 */

/** Field types of an action payload, with the TypeScript type each one gets. */
export type ActionFieldType = "string" | "number" | "boolean" | "string[]" | "number[]" | "object" | "object[]";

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

type ActionRules = IFnRules["actions"];

/** A field type the service allows and the editor can type (an unknown one leaves the action out). */
const isFieldType = (value: unknown, rules: ActionRules): value is ActionFieldType =>
  typeof value === "string" && rules.fieldTypes.includes(value) && Object.hasOwn(TS_TYPES, value);

const payloadOf = (value: unknown, rules: ActionRules): Record<string, ActionFieldType> | null => {
  if (!value || typeof value !== "object" || Array.isArray(value)) return null;
  const entries = Object.entries(value as Record<string, unknown>);
  if (entries.length > rules.maxFields) return null;
  // The pattern is the Function BE's served rule (`GET /manage/rules`), not user input; it is built as served.
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  const fieldName = new RegExp(rules.fieldNamePattern);
  const valid = entries.filter(([field, type]) => fieldName.test(field) && isFieldType(type, rules)) as [string, ActionFieldType][];
  return valid.length === entries.length ? Object.fromEntries(valid) : null;
};

const declarationOf = (item: unknown, rules: ActionRules): IActionDeclaration | null => {
  if (!item || typeof item !== "object") return null;
  const { name, label, payload } = item as { name?: unknown; label?: unknown; payload?: unknown };
  const fields = payloadOf(payload, rules);
  // The pattern is the Function BE's served rule (`GET /manage/rules`), not user input; it is built as served.
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  if (typeof name !== "string" || name.length > rules.maxNameLength || !new RegExp(rules.namePattern).test(name) || !fields) return null;
  return { name, ...(typeof label === "string" ? { label } : {}), payload: fields };
};

/** The valid declarations of an `actions.json` text, in order, names unique (the first wins). A broken text reads as none. */
export const parseActions = (text: string | null | undefined, rules: ActionRules = fnRules().actions): IActionDeclaration[] => {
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
    .slice(0, rules.maxActions)
    .map((item) => declarationOf(item, rules))
    .filter((item): item is IActionDeclaration => {
      if (!item || seen.has(item.name)) return false;
      seen.add(item.name);
      return true;
    });
};

/**
 * Ids of every function of the workspace (its code file `functions/.../<id>.ts`): the targets of `ctx.send.function`.
 * Background jobs need no setting (user decision 2026-12-11): any function can be one.
 */
export const functionTargetsOf = (snapshot: ReadonlyMap<string, string>): string[] =>
  [...new Set([...snapshot.keys()].flatMap((path) => functionIdOf(path) ?? []))].sort((a, b) => a.localeCompare(b));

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
    "// Generated from .blocks/actions.json and the functions of the workspace. Do not edit.",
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
