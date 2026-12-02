/** Early security checks of the editor (warn only; the deploy check stays the gate). */

/** `none` = no check was asked for that version. */
export type ScanStatus = "pending" | "done" | "unavailable" | "failed" | "none";

export type PackageRisk = "none" | "low" | "medium" | "high" | "critical";

export interface IPackageRef {
  name: string;
  version: string;
}

/** The verdict on one package version (`POST scans/packages`). */
export interface IPackageScanResult {
  name: string;
  version: string;
  risk: PackageRisk;
  issueCount: number;
  fixedVersion?: string | null;
  license?: string | null;
  licenseAllowed: boolean;
  blocked: boolean;
  reason?: string | null;
}

export interface IPackageScanAnswer {
  status: ScanStatus;
  results: IPackageScanResult[];
}

/** One finding of the code check of a saved version. */
export interface ICodeScanFinding {
  ruleId: string;
  severity: "error" | "warning";
  path: string;
  line: number;
  message: string;
  fix: string;
}

/** `GET scans/commits/{id}`. */
export interface ICodeScanView {
  commitId: string;
  status: ScanStatus;
  findings: ICodeScanFinding[];
  durationMs: number;
}
