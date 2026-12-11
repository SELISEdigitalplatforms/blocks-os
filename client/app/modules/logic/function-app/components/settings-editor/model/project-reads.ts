import { WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionReads, notificationsOf, packagesOf, type IFunctionReads } from "@/modules/logic/function-app/components/settings-editor/model/code-reads";
import type { IFunctionEntry, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import { runsFor, sortMiddleware } from "@/modules/logic/function-app/utils/middleware-match";
import { functionPathIn, middlewareFile } from "@/modules/logic/function-app/utils/workspace";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";

/** `init.ts` and the middleware that run for the function (rules match, not skipped), in run order: they read config too. */
export const sharedCodePaths = (fn: IFunctionEntry, middleware: readonly IMiddlewareEntry[]) => [
  WORKSPACE_PATHS.INIT,
  ...sortMiddleware(middleware.filter((entry) => runsFor(entry, fn))).map((entry) => middlewareFile(entry.name)),
];

export interface IFunctionUses extends IFunctionReads {
  /** npm packages the function's code (and the shared files that run for it) imports. */
  packages: string[];
  /** Notification configurations it sends with `ctx.notify` (literal names; its code and the shared files that run for it). */
  notifications: string[];
}

/** What one function reads at run time: config names, secret names and npm packages. */
export const functionUses = (
  fn: IFunctionEntry,
  middleware: readonly IMiddlewareEntry[],
  copy: IWorkingCopy | undefined,
  files: ReadonlyMap<string, string>,
): IFunctionUses => {
  const codePath = functionPathIn(copy, fn.id);
  const shared = sharedCodePaths(fn, middleware);
  const paths = [codePath, ...shared];
  return { ...functionReads(codePath, shared, files), packages: packagesOf(paths, files), notifications: notificationsOf(paths, files) };
};

export interface IProjectUses {
  byFunction: Map<string, IFunctionUses>;
  /** Config name → ids of the functions that read it. */
  config: Map<string, string[]>;
  /** Secret name → ids of the functions that read it. */
  secrets: Map<string, string[]>;
}

const addTo = (map: Map<string, string[]>, name: string, functionId: string) => map.set(name, [...(map.get(name) ?? []), functionId]);

/** What every function reads, and for each config / secret name who reads it (a hint from the code text: the build is the real check). */
export const projectUses = (
  functions: readonly IFunctionEntry[],
  middleware: readonly IMiddlewareEntry[],
  copy: IWorkingCopy | undefined,
  files: ReadonlyMap<string, string>,
): IProjectUses => {
  const byFunction = new Map<string, IFunctionUses>();
  const config = new Map<string, string[]>();
  const secrets = new Map<string, string[]>();
  functions.forEach((fn) => {
    const uses = functionUses(fn, middleware, copy, files);
    byFunction.set(fn.id, uses);
    uses.config.forEach(({ name }) => addTo(config, name, fn.id));
    uses.secrets.forEach(({ name }) => addTo(secrets, name, fn.id));
  });
  return { byFunction, config, secrets };
};
