import { CLIENT_MODULE_NAME } from "@/modules/logic/function-app/constants/sdk-types";
import type { IExample } from "@/modules/logic/function-app/constants/guide-examples";
import type { IWorkspaceChangeOp } from "@/modules/logic/function-app/types/functions-editor.types";
import { configNamesIn, packagesIn, secretNamesIn } from "@/modules/logic/function-app/utils/code-scan";
import { serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import {
  functionFile,
  functionIdOf,
  functionSettingsFile,
  middlewareFile,
  middlewareNameOf,
  middlewareSettingsFile,
} from "@/modules/logic/function-app/utils/workspace";

export interface IExamplePlan {
  /** The function id or middleware name the example gets (made unique). */
  id: string;
  /** The code file, which "Use this example" opens. */
  codePath: string;
  settingsPath: string;
  /** Both files in one batch. */
  ops: IWorkspaceChangeOp[];
}

/** `name`, or `name-2`, `name-3` … when the name is taken. */
export const uniqueName = (wanted: string, taken: ReadonlySet<string>): string => {
  if (!taken.has(wanted)) return wanted;
  let counter = 2;
  while (taken.has(`${wanted}-${counter}`)) counter += 1;
  return `${wanted}-${counter}`;
};

/**
 * What "Use this example" writes: the code file and its settings file as one `workspace/changes` batch. A function id
 * or middleware name that already exists is not overwritten: the example gets the next free name instead.
 */
export const planExample = (example: IExample, existingPaths: Iterable<string>): IExamplePlan => {
  const paths = [...existingPaths];
  const isMiddleware = example.kind === "middleware";
  const taken = new Set(paths.map((path) => (isMiddleware ? middlewareNameOf(path) : functionIdOf(path))).filter((name): name is string => name !== null));
  const id = uniqueName(example.id, taken);
  const codePath = isMiddleware ? middlewareFile(id) : functionFile(id);
  const settingsPath = isMiddleware ? middlewareSettingsFile(id) : functionSettingsFile(id);
  const settings = isMiddleware ? example.middlewareSettings : example.settings;
  return {
    id,
    codePath,
    settingsPath,
    ops: [
      { op: "put", path: codePath, content: example.code },
      { op: "put", path: settingsPath, content: serializeSettings(settings ?? {}) },
    ],
  };
};

/** What an example adds, read from its code and settings, for the "What it adds" panel. */
export interface IExampleFacts {
  /** `POST /orders`, or the trigger's name when the function has no route. */
  triggers: string[];
  /** `private` = only signed-in callers. */
  visibility: "public" | "signed-in" | "private";
  collections: string[];
  packages: string[];
  secrets: string[];
  config: string[];
}

const COLLECTION_NAME = /collection\(\s*["'`]([^"'`]+)["'`]/g;

export const exampleFacts = (example: IExample): IExampleFacts => {
  const settings = example.settings;
  const routes = (settings?.routes ?? []).map((route) => `${route.method} ${route.path}`);
  const fallback = example.kind === "middleware" ? ["before"] : [];
  const triggers = routes.length > 0 ? routes : (settings?.triggers ?? fallback);
  return {
    triggers,
    visibility: settings?.visibility === "public" || settings?.visibility === "signed-in" ? settings?.visibility : "private",
    collections: [...new Set([...example.code.matchAll(COLLECTION_NAME)].map((match) => match[1]))],
    packages: packagesIn(example.code).filter((name) => name !== CLIENT_MODULE_NAME),
    secrets: secretNamesIn(example.code),
    config: configNamesIn(example.code),
  };
};
