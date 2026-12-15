import { FUNCTION_TEMPLATES, LIB_TEMPLATE, middlewareTemplate } from "@/modules/logic/function-app/constants/templates";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { DEFAULT_MIDDLEWARE_ORDER, serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import { NEW_FUNCTION_SETTINGS } from "@/modules/logic/function-app/utils/new-function-settings";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";
import { WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { fnRules, maxSubFoldersOf } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type { IFnRules } from "@/modules/logic/function-app/types/fn-rules.types";
import {
  functionIdOf,
  functionSettingsFile,
  middlewareNameOf,
  middlewareSettingsFile,
  presentFiles,
} from "@/modules/logic/function-app/utils/workspace";

/** A new `.blocks/actions.json`: no actions declared yet (a JSON array of `{ name, label?, payload }`). */
export const ACTIONS_TEMPLATE = "[]\n";

/** The folders where files are added inline. */
export type AddRoot = "functions/" | "middleware/" | "lib/";

const FOLDER = /^[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}$/;
/** File name rules: a function id is the service's rule; middleware and lib names are OS workspace rules. */
const nameRuleOf = (root: AddRoot, rules: IFnRules): RegExp =>
  ({
    // The pattern is the Function BE's served rule (`GET /manage/rules`), not user input; it is built as served.
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    "functions/": new RegExp(rules.functionId.pattern),
    "middleware/": /^[A-Za-z0-9_-]{1,64}$/,
    "lib/": /^[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}$/,
  })[root];

/** Why a new file cannot be made, as an i18n key, or null. */
export type NewFileProblem = "NEW_FILE.EMPTY" | "NEW_FILE.BAD_NAME" | "NEW_FILE.BAD_FOLDER" | "NEW_FILE.TOO_DEEP" | "NEW_FILE.TAKEN" | "NEW_FILE.NEEDS_FOLDER";

/**
 * The path of a new file from the folder it is added in and the typed name (`stripe`, `payments/stripe`; `.ts` is
 * fixed). Returns the path or the problem.
 */
export const newFilePath = (
  folder: string,
  typed: string,
  copy: IWorkingCopy | undefined,
  options: { needsFolder?: boolean } = {},
  rules: IFnRules = fnRules(),
): { path: string; problem: null } | { path: null; problem: NewFileProblem } => {
  const root = (["functions/", "middleware/", "lib/"] as const).find((item) => folder.startsWith(item));
  const text = typed.trim().replace(/\.ts$/, "");
  if (!root || !text) return { path: null, problem: "NEW_FILE.EMPTY" };
  const parts = text.split("/");
  const name = parts.pop() ?? "";
  const folders = [...folder.slice(root.length).split("/").filter(Boolean), ...parts];
  if (options.needsFolder && parts.length === 0) return { path: null, problem: "NEW_FILE.NEEDS_FOLDER" };
  if (folders.some((item) => !FOLDER.test(item))) return { path: null, problem: "NEW_FILE.BAD_FOLDER" };
  if (folders.length > maxSubFoldersOf(root, rules)) return { path: null, problem: "NEW_FILE.TOO_DEEP" };
  if (!nameRuleOf(root, rules).test(name)) return { path: null, problem: "NEW_FILE.BAD_NAME" };
  const path = [root.slice(0, -1), ...folders, `${name}.ts`].join("/");
  const existing = presentFiles(copy).map((file) => file.path);
  const isFunction = root === "functions/";
  const taken =
    existing.includes(path) ||
    (isFunction && (rules.reservedNames.includes(name) || existing.some((other) => functionIdOf(other) === name))) ||
    (root === "middleware/" && existing.some((other) => middlewareNameOf(other) === name));
  return taken ? { path: null, problem: "NEW_FILE.TAKEN" } : { path, problem: null };
};

/** The files a new path writes: the code, plus the settings file of a function (`functionSettings`) or a middleware. */
export const newFileContents = (
  path: string,
  middlewareOrders: number[],
  functionSettings: IFunctionSettings = NEW_FUNCTION_SETTINGS,
): { path: string; content: string }[] => {
  if (path === WORKSPACE_PATHS.ACTIONS) return [{ path, content: ACTIONS_TEMPLATE }];
  const functionId = functionIdOf(path);
  if (functionId) {
    return [
      { path, content: FUNCTION_TEMPLATES[0].code },
      { path: functionSettingsFile(functionId), content: serializeSettings(functionSettings) },
    ];
  }
  const middleware = middlewareNameOf(path);
  if (middleware) {
    const order = middlewareOrders.length ? Math.max(...middlewareOrders) + 1 : DEFAULT_MIDDLEWARE_ORDER;
    return [
      { path, content: middlewareTemplate(middleware, ["before"]) },
      { path: middlewareSettingsFile(middleware), content: serializeSettings({ order, phases: ["before"] }) },
    ];
  }
  return [{ path, content: LIB_TEMPLATE }];
};
