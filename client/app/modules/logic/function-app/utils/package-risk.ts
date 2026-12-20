import type { IPackageRef, IPackageScanResult } from "@/modules/logic/function-app/types/security-scan.types";

/** What the package check means for the person: nothing, a warning, or "cannot be added here". */
export type PackageWarningKind = "blocked-license" | "blocked" | "high-risk" | "issue";

export interface IPackageWarning {
  kind: PackageWarningKind;
  /** A version without the issue, when the check knows one. */
  fixedVersion: string | null;
}

/** i18n key of each warning (namespace `logic.function-app`), without and with a version to use. */
export const PACKAGE_WARNING_TEXT: Readonly<Record<PackageWarningKind, { plain: string; withFix: string }>> = {
  "blocked-license": { plain: "SECURITY.LICENSE_NOT_ALLOWED", withFix: "SECURITY.LICENSE_NOT_ALLOWED" },
  blocked: { plain: "SECURITY.NOT_ALLOWED", withFix: "SECURITY.NOT_ALLOWED" },
  "high-risk": { plain: "SECURITY.HIGH_RISK", withFix: "SECURITY.HIGH_RISK_USE" },
  issue: { plain: "SECURITY.ISSUE", withFix: "SECURITY.ISSUE_USE" },
};

export const packageKey = (name: string, version: string) => `${name}@${version}`;

const kindOf = (result: IPackageScanResult): PackageWarningKind | null => {
  if (result.blocked) return result.licenseAllowed ? "blocked" : "blocked-license";
  if (result.risk === "high" || result.risk === "critical") return "high-risk";
  return result.risk === "medium" ? "issue" : null;
};

/** The warning to show for one verdict, or null when there is nothing to say (no or low risk). */
export const packageWarning = (result: IPackageScanResult | undefined): IPackageWarning | null => {
  if (!result) return null;
  const kind = kindOf(result);
  if (!kind) return null;
  const fixed = result.fixedVersion && result.fixedVersion !== result.version ? result.fixedVersion : null;
  return { kind, fixedVersion: kind.startsWith("blocked") ? null : fixed };
};

export const isBlocked = (warning: IPackageWarning | null) => warning?.kind === "blocked" || warning?.kind === "blocked-license";

/** The translated sentence of a warning; `t` is the module's translate function. */
export const warningText = (warning: IPackageWarning, t: (key: string, values?: Record<string, string>) => string) => {
  const text = PACKAGE_WARNING_TEXT[warning.kind];
  return warning.fixedVersion ? t(text.withFix, { version: warning.fixedVersion }) : t(text.plain);
};

/** Verdicts by `name@version`. */
export const resultsByKey = (results: readonly IPackageScanResult[] | undefined) =>
  new Map((results ?? []).map((result) => [packageKey(result.name, result.version), result]));

/** Unique packages in a stable order (the query key of a check). */
export const uniquePackages = (packages: readonly IPackageRef[]) => {
  const seen = new Map<string, IPackageRef>();
  packages.forEach((item) => {
    if (item.name && item.version) seen.set(packageKey(item.name, item.version), item);
  });
  return [...seen.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([, item]) => item);
};
