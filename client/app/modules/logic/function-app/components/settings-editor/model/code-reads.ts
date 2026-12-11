import { configNamesIn, packagesIn, secretNamesIn } from "@/modules/logic/function-app/utils/code-scan";
import { notificationNamesIn } from "@/modules/logic/function-app/utils/notify-scan";

/**
 * What a function reads and who imports a lib file, found by text in the working copy files. A hint for the screens:
 * names built at runtime (`ctx.config[name]`) are not found; the build is the real check.
 */

const IMPORT_FROM = /\b(?:from|import)\s*["']([^"']+)["']/g;
const DYNAMIC_IMPORT = /\bimport\(\s*["']([^"']+)["']/g;
const LIB_ALIAS = "@lib/";

const specifiersIn = (code: string) => [...code.matchAll(IMPORT_FROM), ...code.matchAll(DYNAMIC_IMPORT)].map((match) => match[1]);

const folderOf = (path: string) => path.slice(0, path.lastIndexOf("/") + 1);

/** `a/b/../c/./d` → `a/c/d`; null when it climbs above the workspace root. */
const normalize = (path: string): string | null => {
  const parts: string[] = [];
  for (const part of path.split("/")) {
    if (part === "..") {
      if (parts.length === 0) return null;
      parts.pop();
    } else if (part !== "." && part !== "") {
      parts.push(part);
    }
  }
  return parts.join("/");
};

/** The workspace file an import points to (`@lib/x`, `./x`, `../lib/x`), or null for packages and missing files. */
export const resolveImport = (from: string, specifier: string, files: ReadonlyMap<string, string>): string | null => {
  let base: string | null = null;
  if (specifier.startsWith(LIB_ALIAS)) base = `lib/${specifier.slice(LIB_ALIAS.length)}`;
  else if (specifier.startsWith(".")) base = normalize(`${folderOf(from)}${specifier}`);
  if (base === null) return null;
  const stem = base.replace(/\.(?:ts|js)$/, "");
  return [`${stem}.ts`, `${stem}/index.ts`].find((candidate) => files.has(candidate)) ?? null;
};

export interface ICodeReads {
  config: string[];
  secrets: string[];
}

/** The workspace files a file reads: itself and every workspace file it imports, followed through. */
const reachableFiles = (path: string, files: ReadonlyMap<string, string>): Array<[string, string]> => {
  const seen = new Set<string>();
  const result: Array<[string, string]> = [];
  const queue = [path];
  while (queue.length > 0) {
    const current = queue.pop() as string;
    const code = files.get(current);
    if (seen.has(current) || code === undefined) continue;
    seen.add(current);
    result.push([current, code]);
    specifiersIn(code).forEach((specifier) => {
      const target = resolveImport(current, specifier, files);
      if (target) queue.push(target);
    });
  }
  return result;
};

const sortedNames = (names: Set<string>) => [...names].sort((a, b) => a.localeCompare(b));

/** Config and secret names a file reads, its own and those of the workspace files it imports (followed through). */
export const codeReads = (path: string, files: ReadonlyMap<string, string>): ICodeReads => {
  const config = new Set<string>();
  const secrets = new Set<string>();
  reachableFiles(path, files).forEach(([, code]) => {
    configNamesIn(code).forEach((name) => config.add(name));
    secretNamesIn(code).forEach((name) => secrets.add(name));
  });
  return { config: sortedNames(config), secrets: sortedNames(secrets) };
};

/** npm packages a file imports, its own and those of the workspace files it imports (followed through). */
export const packagesOf = (paths: readonly string[], files: ReadonlyMap<string, string>): string[] => {
  const names = new Set<string>();
  paths.forEach((path) => reachableFiles(path, files).forEach(([, code]) => packagesIn(code).forEach((name) => names.add(name))));
  return sortedNames(names);
};

/** Notification configurations the files send with `ctx.notify` (literal names), their own and those of what they import. */
export const notificationsOf = (paths: readonly string[], files: ReadonlyMap<string, string>): string[] => {
  const names = new Set<string>();
  paths.forEach((path) => reachableFiles(path, files).forEach(([, code]) => notificationNamesIn(code).forEach((name) => names.add(name))));
  return sortedNames(names);
};

export interface IReadName {
  name: string;
  /** The shared file (init.ts, a middleware) that reads it; unset when the function's own code reads it. */
  from?: string;
}

export interface IFunctionReads {
  config: IReadName[];
  secrets: IReadName[];
}

/** Names of `shared`, each with the first file that reads it; those in `own` are left out (the function reads them itself). */
const sharedNames = (own: readonly string[], shared: ReadonlyMap<string, string>): IReadName[] =>
  [...shared].filter(([name]) => !own.includes(name)).map(([name, from]) => ({ name, from }));

const byName = (a: IReadName, b: IReadName) => a.name.localeCompare(b.name);

/**
 * What a function reads at run time: its own code, plus `init.ts` and the middleware that run for it (`sharedPaths`, in
 * run order), each with what they import. A name read by a shared file carries that file in `from`.
 */
export const functionReads = (codePath: string, sharedPaths: readonly string[], files: ReadonlyMap<string, string>): IFunctionReads => {
  const own = codeReads(codePath, files);
  const config = new Map<string, string>();
  const secrets = new Map<string, string>();
  sharedPaths.forEach((path) => {
    const reads = codeReads(path, files);
    reads.config.forEach((name) => config.has(name) || config.set(name, path));
    reads.secrets.forEach((name) => secrets.has(name) || secrets.set(name, path));
  });
  return {
    config: [...own.config.map((name) => ({ name })), ...sharedNames(own.config, config)].sort(byName),
    secrets: [...own.secrets.map((name) => ({ name })), ...sharedNames(own.secrets, secrets)].sort(byName),
  };
};

export interface IImporter {
  path: string;
  /** 1-based line of the import. */
  line: number;
}

/** The workspace files that import a lib file directly, with the line of the import. */
export const importersOf = (libPath: string, files: ReadonlyMap<string, string>): IImporter[] => {
  const result: IImporter[] = [];
  files.forEach((code, path) => {
    if (path === libPath || path.startsWith(".blocks/")) return;
    const index = code.split("\n").findIndex((text) => specifiersIn(text).some((specifier) => resolveImport(path, specifier, files) === libPath));
    if (index >= 0) result.push({ path, line: index + 1 });
  });
  return result.sort((a, b) => a.path.localeCompare(b.path));
};
