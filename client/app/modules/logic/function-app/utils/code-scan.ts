/**
 * What a TypeScript file reads, found by text: `ctx.config.NAME` / `ctx.config["NAME"]`, `ctx.secret("NAME")`, and
 * the npm packages it imports. A hint for the screens, not a parser: the build is the real check.
 */

const CONFIG_DOT = /ctx\.config\.([A-Za-z_$][\w$]*)/g;
const CONFIG_INDEX = /ctx\.config\[\s*["'`]([^"'`]+)["'`]\s*\]/g;
const SECRET_CALL = /ctx\.secret\(\s*["'`]([^"'`]+)["'`]\s*\)/g;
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
