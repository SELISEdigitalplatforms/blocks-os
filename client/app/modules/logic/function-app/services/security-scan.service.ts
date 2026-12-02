import { api } from "@/lib/http-client";
import { FUNCTION_APP_ENDPOINTS as E } from "@/modules/logic/function-app/constants/function-app.constant";
import type { ICodeScanView, IPackageRef, IPackageScanAnswer } from "@/modules/logic/function-app/types/security-scan.types";

/** The server takes at most 50 packages per check. */
export const MAX_SCAN_PACKAGES = 50;

/** Early security checks: packages before they are added, the code check of a saved version. */
export class SecurityScanService {
  private readonly http = api.logic;

  scanPackages = (packages: readonly IPackageRef[]): Promise<IPackageScanAnswer> =>
    this.http.post(E.SCANS_PACKAGES, { packages: packages.slice(0, MAX_SCAN_PACKAGES) });

  getCommitScan = (commitId: string): Promise<ICodeScanView> => this.http.get(`${E.SCANS_COMMITS}/${encodeURIComponent(commitId)}`);
}

export const securityScanService = new SecurityScanService();
