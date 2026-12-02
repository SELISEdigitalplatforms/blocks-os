import { configNamesIn, secretNamesIn } from "@/modules/logic/function-app/utils/code-scan";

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

/** Config and secret names a file reads, its own and those of the workspace files it imports (followed through). */
export const codeReads = (path: string, files: ReadonlyMap<string, string>): ICodeReads => {
  const seen = new Set<string>();
  const config = new Set<string>();
  const secrets = new Set<string>();
  const queue = [path];
  while (queue.length > 0) {
    const current = queue.pop() as string;
    const code = files.get(current);
    if (seen.has(current) || code === undefined) continue;
    seen.add(current);
    configNamesIn(code).forEach((name) => config.add(name));
    secretNamesIn(code).forEach((name) => secrets.add(name));
    specifiersIn(code).forEach((specifier) => {
      const target = resolveImport(current, specifier, files);
      if (target) queue.push(target);
    });
  }
  const sorted = (names: Set<string>) => [...names].sort((a, b) => a.localeCompare(b));
  return { config: sorted(config), secrets: sorted(secrets) };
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
