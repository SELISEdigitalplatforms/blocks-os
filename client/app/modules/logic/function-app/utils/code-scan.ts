/**
 * What a TypeScript file reads, found by text: `ctx.config.NAME` / `ctx.config["NAME"]`, `ctx.secrets.get("NAME")`, and
 * the npm packages it imports. A hint for the screens, not a parser: the build is the real check.
 */

const CONFIG_DOT = /ctx\.config\.([A-Za-z_$][\w$]*)/g;
const CONFIG_INDEX = /ctx\.config\[\s*["'`]([^"'`]+)["'`]\s*\]/g;
const SECRET_CALL = /ctx\.secrets\.get\(\s*["'`]([^"'`]+)["'`]\s*\)/g;
const IMPORT_FROM = /(?:import|export)\s[^'"`;]*?from\s*["']([^"']+)["']/g;
const IMPORT_BARE = /import\s*["']([^"']+)["']/g;
const DYNAMIC_IMPORT = /import\(\s*["']([^"']+)["']\s*\)/g;

const collect = (text: string, patterns: RegExp[]) => {
  const found = new Set<string>();
  patterns.forEach((pattern) => {
    for (const match of text.matchAll(pattern)) found.add(match[1]);
  });
  return [...found].sort((a, b) => a.localeCompare(b));
};

export const configNamesIn = (code: string) => collect(code, [CONFIG_DOT, CONFIG_INDEX]);

export const secretNamesIn = (code: string) => collect(code, [SECRET_CALL]);

/** The npm package of an import specifier, or null for `@lib/…`, relative paths and Node built-ins. */
export const packageOfSpecifier = (specifier: string): string | null => {
  if (specifier.startsWith(".") || specifier.startsWith("/") || specifier.startsWith("@lib/") || specifier.startsWith("node:")) {
    return null;
  }
  const parts = specifier.split("/");
  if (specifier.startsWith("@")) return parts.length >= 2 ? `${parts[0]}/${parts[1]}` : null;
  return parts[0] || null;
};

export const packagesIn = (code: string) =>
  collect(code, [IMPORT_FROM, IMPORT_BARE, DYNAMIC_IMPORT])
    .map(packageOfSpecifier)
    .filter((name): name is string => name !== null)
    .filter((name, index, all) => all.indexOf(name) === index);

export interface IEnvUse {
  name: string;
  kind: "config" | "secret";
  /** Set: a config value exists / the secret is readable by functions. */
  isSet: boolean;
}

/** Config and secret names a file reads, with whether the tenant has them. */
export const envUsesIn = (code: string, config: Record<string, string>, secretNames: readonly string[]): IEnvUse[] => [
  ...configNamesIn(code).map((name) => ({ name, kind: "config" as const, isSet: Object.hasOwn(config, name) && config[name] !== "" })),
  ...secretNamesIn(code).map((name) => ({ name, kind: "secret" as const, isSet: secretNames.includes(name) })),
];

/** Secrets read in code that functions may not read (not in the tenant's readable secret names). */
export const missingSecretsIn = (code: string, secretNames: readonly string[]) =>
  secretNamesIn(code).filter((name) => !secretNames.includes(name));

/* ------------------------------------------------------------------ imports of packages that are not installed */

/** Modules every function can import without package.json: the SDK (`@seliseblocks/client`, also `/functions`) and Node's own. */
const BUILT_IN_MODULES = new Set([
  "@seliseblocks/client",
  "assert",
  "buffer",
  "child_process",
  "crypto",
  "events",
  "fs",
  "http",
  "https",
  "net",
  "os",
  "path",
  "querystring",
  "stream",
  "string_decoder",
  "timers",
  "tls",
  "url",
  "util",
  "zlib",
]);

const IMPORT_SPECIFIER = /(?:\bfrom|\bimport|(?<![.\w$])require)[\s(]*(["'])([^"']+)\1/g;
const SOURCE_FILE = /\.(?:ts|tsx|js|mjs|cjs)$/;

/** One import of a package that package.json does not list: 1-based line, columns of the name inside the quotes. */
export interface IMissingImport {
  path: string;
  name: string;
  line: number;
  startColumn: number;
  endColumn: number;
}

/** Packages imported on one line, with where the name sits. A line that starts with a comment is skipped. */
const importsOnLine = (text: string) => {
  if (text.trimStart().startsWith("//") || text.trimStart().startsWith("*")) return [];
  return [...text.matchAll(IMPORT_SPECIFIER)].flatMap((match) => {
    const name = packageOfSpecifier(match[2]);
    if (!name || BUILT_IN_MODULES.has(name)) return [];
    const startColumn = match.index + match[0].lastIndexOf(match[2]) + 1;
    return [{ name, startColumn, endColumn: startColumn + name.length }];
  });
};

/** Every import of one source file whose package is not in `installed` (name → version). */
export const missingImportsIn = (path: string, code: string, installed: Readonly<Record<string, string>>): IMissingImport[] =>
  code.split("\n").flatMap((text, index) =>
    importsOnLine(text)
      .filter((site) => !Object.hasOwn(installed, site.name))
      .map((site) => ({ path, name: site.name, line: index + 1, startColumn: site.startColumn, endColumn: site.endColumn })),
  );

/** Missing package imports over a set of files (path → content). Settings files and package.json are not source. */
export const missingPackageImports = (files: ReadonlyMap<string, string>, installed: Readonly<Record<string, string>>): IMissingImport[] =>
  [...files.entries()]
    .filter(([path]) => SOURCE_FILE.test(path) && !path.startsWith(".blocks/"))
    .flatMap(([path, code]) => missingImportsIn(path, code, installed));

/* ------------------------------------------------------------------ where an error happened */

const TOKEN_SEPARATORS = /[\s()[\]"'`<>,;]+/;
const SOURCE_EXTENSIONS = [".ts", ".tsx", ".js", ".mjs", ".cjs"];

export interface IErrorLocation {
  path: string;
  line: number;
  column: number | null;
}

/** The workspace file a path in a message points to: the same path, or one that ends the other (`/app/functions/a.ts`). */
const workspacePathFor = (candidate: string, paths: readonly string[]) => {
  const exact = paths.find((path) => path === candidate);
  if (exact) return exact;
  const related = paths.filter((path) => candidate.endsWith(`/${path}`) || path.endsWith(`/${candidate}`));
  return related.length === 1 ? related[0] : null;
};

const withoutTrailingPunctuation = (token: string) => {
  let end = token.length;
  while (end > 0 && ".:".includes(token[end - 1])) end -= 1;
  return token.slice(0, end);
};

/** `file.ts:8:5` or `file.ts:8` split into its parts, or null when the token is not like that. */
const placeInToken = (token: string): { file: string; line: number; column: number | null } | null => {
  const parts = token.split(":");
  const numbers: number[] = [];
  while (parts.length > 1 && numbers.length < 2 && /^\d+$/.test(parts.at(-1) ?? "")) numbers.unshift(Number(parts.pop()));
  const file = parts.join(":");
  if (numbers.length === 0 || numbers[0] < 1 || !SOURCE_EXTENSIONS.some((extension) => file.endsWith(extension))) return null;
  return { file, line: numbers[0], column: numbers[1] ?? null };
};

/**
 * The first `file.ts:line[:column]` in an error message or log line that names a file of the workspace, or null.
 * Names that match several files (the same file name in two folders) are not guessed.
 */
export const parseErrorLocation = (text: string, paths: readonly string[]): IErrorLocation | null => {
  for (const token of text.split(TOKEN_SEPARATORS)) {
    const place = placeInToken(withoutTrailingPunctuation(token));
    const path = place ? workspacePathFor(place.file, paths) : null;
    if (place && path) return { path, line: place.line, column: place.column };
  }
  return null;
};
