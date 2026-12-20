/**
 * What a TypeScript file reads, found by text: `ctx.config.NAME` / `ctx.config["NAME"]` (also with `?.`), destructuring
 * (`const { A, B: b } = ctx.config`), an alias (`const cfg = ctx.config`, `const { config } = ctx`), `ctx.secrets.get("NAME")`,
 * and the npm packages it imports. A hint for the screens, not a parser: the build is the real check. A name built at
 * run time in a template literal (`ctx.config[\`${prefix}.KEY\`]`) is not a real name and is left out.
 */
import { isBlockedModule } from "@/modules/logic/function-app/hooks/fn-rules-store";

const IDENT = "[A-Za-z_$][\\w$]*";
const QUOTED_NAME = "\\[\\s*[\"'`]([^\"'`]+)[\"'`]\\s*\\]";
/** Not followed by more of a path or name: `ctx.config` alone, not `ctx.config.x` or `ctx.configs`. */
const WHOLE = "(?![\\w$.[?])";
const ENDS_WORD = "(?![\\w$.])";

const CONFIG_DOT = new RegExp(`ctx\\.config\\??\\.(${IDENT})`, "g");
const CONFIG_INDEX = new RegExp(`ctx\\.config(?:\\?\\.)?${QUOTED_NAME}`, "g");
const SECRET_CALL = /ctx\.secrets\??\.get\(\s*["'`]([^"'`]+)["'`]\s*\)/g;
const CONFIG_DESTRUCTURE = new RegExp(`\\b(?:const|let)\\s*\\{([^}]*)\\}\\s*=\\s*ctx\\.config${WHOLE}`, "g");
const CONFIG_ALIAS = new RegExp(`\\b(?:const|let|var)\\s+(${IDENT})\\s*=\\s*ctx\\.config${WHOLE}`, "g");
const CTX_DESTRUCTURE = new RegExp(`\\b(?:const|let)\\s*\\{([^}]*)\\}\\s*=\\s*ctx${ENDS_WORD}`, "g");
const IMPORT_FROM = /(?:import|export)\s[^'"`;]*?from\s*["']([^"']+)["']/g;
const IMPORT_BARE = /import\s*["']([^"']+)["']/g;
const DYNAMIC_IMPORT = /import\(\s*["']([^"']+)["']\s*\)/g;

const STRING_LITERAL = /"[^"]*"|'[^']*'|`[^`]*`/g;
const LEADING_IDENT = new RegExp(`^${IDENT}`);

const sortedNames = (names: Iterable<string>) => [...names].sort((a, b) => a.localeCompare(b));

/** A name with a `${...}` part is built at run time: no config entry or secret has that text as its name. */
const isLiteralName = (name: string) => !name.includes("${");

const collect = (text: string, patterns: RegExp[]) => {
  const found = new Set<string>();
  patterns.forEach((pattern) => {
    for (const match of text.matchAll(pattern)) found.add(match[1]);
  });
  return sortedNames(found);
};

/** The properties named in a destructuring body (`A, B: b, C = "x", ...rest`) as { key, alias }; rest is skipped. */
const destructured = (body: string) =>
  body
    .replaceAll(STRING_LITERAL, '""')
    .split(",")
    .flatMap((part) => {
      const [left, right] = part.split(":");
      const key = LEADING_IDENT.exec(left.trim())?.[0];
      if (!key) return [];
      const alias = right === undefined ? key : (LEADING_IDENT.exec(right.trim())?.[0] ?? key);
      return [{ key, alias }];
    });

const escapeIdent = (name: string) => name.replaceAll("$", String.raw`\$`);

/** Local names that hold `ctx.config` (`const cfg = ctx.config`, `const { config } = ctx`, `const { config: cfg } = ctx`). */
const aliasesOf = (code: string, property: "config" | "secrets") => {
  const names = new Set<string>();
  if (property === "config") for (const match of code.matchAll(CONFIG_ALIAS)) names.add(match[1]);
  for (const match of code.matchAll(CTX_DESTRUCTURE)) {
    destructured(match[1])
      .filter((item) => item.key === property)
      .forEach((item) => names.add(item.alias));
  }
  return names;
};

/** The config names read through one local name: `cfg.NAME`, `cfg?.NAME`, `cfg["NAME"]`, `const { NAME } = cfg`. */
const configReadsVia = (code: string, alias: string) => {
  const name = escapeIdent(alias);
  // `name` is an identifier the IDENT pattern matched ([A-Za-z_$][\w$]*) with `$` escaped, so it adds only literal
  // characters, no regex syntax, and the pattern's shape stays fixed. A regex keeps the lookbehind and alternatives.
  const names = collect(code, [
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    new RegExp(`(?<![\\w$.])${name}\\??\\.(${IDENT})`, "g"),
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    new RegExp(`(?<![\\w$.])${name}(?:\\?\\.)?${QUOTED_NAME}`, "g"),
  ]);
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  const body = new RegExp(`\\b(?:const|let)\\s*\\{([^}]*)\\}\\s*=\\s*${name}${WHOLE}`, "g");
  return [...names, ...[...code.matchAll(body)].flatMap((match) => destructured(match[1]).map((item) => item.key))];
};

export const configNamesIn = (code: string) => {
  const found = new Set(collect(code, [CONFIG_DOT, CONFIG_INDEX]));
  for (const match of code.matchAll(CONFIG_DESTRUCTURE)) destructured(match[1]).forEach((item) => found.add(item.key));
  aliasesOf(code, "config").forEach((alias) => configReadsVia(code, alias).forEach((name) => found.add(name)));
  return sortedNames([...found].filter(isLiteralName));
};

export const secretNamesIn = (code: string) => {
  const found = new Set(collect(code, [SECRET_CALL]));
  aliasesOf(code, "secrets").forEach((alias) => {
    // The alias is an escaped identifier, as in configReadsVia above.
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    const call = new RegExp(`(?<![\\w$.])${escapeIdent(alias)}\\??\\.get\\(\\s*["'\`]([^"'\`]+)["'\`]\\s*\\)`, "g");
    collect(code, [call]).forEach((name) => found.add(name));
  });
  return sortedNames([...found].filter(isLiteralName));
};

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

/** One import of a module the build refuses (`net`, `node:http`, ...): 1-based line, columns of the name inside the quotes. */
export interface IBlockedImport {
  path: string;
  name: string;
  line: number;
  startColumn: number;
  endColumn: number;
}

/** Every import of one source file whose module the build refuses (the service's `blockedModules` rule). */
export const blockedImportsIn = (path: string, code: string): IBlockedImport[] =>
  code.split("\n").flatMap((text, index) => {
    if (text.trimStart().startsWith("//") || text.trimStart().startsWith("*")) return [];
    return [...text.matchAll(IMPORT_SPECIFIER)]
      .filter((match) => isBlockedModule(match[2]))
      .map((match) => {
        const startColumn = match.index + match[0].lastIndexOf(match[2]) + 1;
        return { path, name: match[2], line: index + 1, startColumn, endColumn: startColumn + match[2].length };
      });
  });

/** Refused imports over a set of files (path -> content), as `missingPackageImports` does for missing packages. */
export const blockedImports = (files: ReadonlyMap<string, string>): IBlockedImport[] =>
  [...files.entries()].filter(([path]) => SOURCE_FILE.test(path) && !path.startsWith(".blocks/")).flatMap(([path, code]) => blockedImportsIn(path, code));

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
