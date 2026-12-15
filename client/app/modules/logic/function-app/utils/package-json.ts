/** The tenant-wide package list lives in `package.json` (`dependencies`, exact versions only). */

const EXACT_VERSION = /^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/;

const parseObject = (text: string | null | undefined): Record<string, unknown> => {
  if (!text?.trim()) return {};
  try {
    const value: unknown = JSON.parse(text);
    return value && typeof value === "object" && !Array.isArray(value) ? (value as Record<string, unknown>) : {};
  } catch {
    return {};
  }
};

/** Package name → version, from `dependencies`. A broken file reads as no packages. */
export const parsePackages = (text: string | null | undefined): Record<string, string> => {
  const dependencies = parseObject(text).dependencies;
  if (!dependencies || typeof dependencies !== "object" || Array.isArray(dependencies)) return {};
  return Object.fromEntries(Object.entries(dependencies as Record<string, unknown>).filter((entry): entry is [string, string] => typeof entry[1] === "string"));
};

export const isExactVersion = (version: string) => EXACT_VERSION.test(version);

/** `package.json` with new dependencies; other fields are kept, `type: module` is set when missing. */
export const writePackages = (text: string | null | undefined, packages: Record<string, string>): string => {
  const current = parseObject(text);
  const next = { type: "module", ...current, dependencies: packages };
  return `${JSON.stringify(next, null, 2)}\n`;
};

/** A pre-release version (`4.0.0-beta.3`). */
export const isPrerelease = (version: string) => version.includes("-");

/** The major part of a version, or null. */
export const majorOf = (version: string) => {
  const major = Number(version.split(".")[0]);
  return Number.isInteger(major) ? major : null;
};

/** The list without `from`, with `to` at `version` (kept as is when `to` is already listed). */
export const replacePackage = (packages: Readonly<Record<string, string>>, from: string, to: string, version: string): Record<string, string> => {
  const rest = Object.fromEntries(Object.entries(packages).filter(([name]) => name !== from));
  return { ...rest, [to]: rest[to] ?? version };
};
