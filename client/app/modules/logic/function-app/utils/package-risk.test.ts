import { describe, expect, it } from "vitest";
import { isBlocked, packageWarning, uniquePackages, warningText } from "@/modules/logic/function-app/utils/package-risk";
import type { IPackageScanResult } from "@/modules/logic/function-app/types/security-scan.types";

const LODASH = "lodash";
const result = (overrides: Partial<IPackageScanResult>): IPackageScanResult => ({
  name: LODASH,
  version: "4.17.20",
  risk: "none",
  issueCount: 0,
  fixedVersion: null,
  license: "MIT",
  licenseAllowed: true,
  blocked: false,
  reason: "GHSA-0000-0000-0000",
  ...overrides,
});
const t = (key: string, values?: Record<string, string>) => (values?.version ? `${key}:${values.version}` : key);

describe("packageWarning", () => {
  it("a high risk with a fixed version says which version to use", () => {
    const warning = packageWarning(result({ risk: "critical", issueCount: 2, fixedVersion: "4.17.21" }));

    expect(warning).toEqual({ kind: "high-risk", fixedVersion: "4.17.21" });
    expect(warningText(warning!, t)).toBe("SECURITY.HIGH_RISK_USE:4.17.21");
  });

  it("a blocked license cannot be added and offers no other version", () => {
    const warning = packageWarning(result({ blocked: true, licenseAllowed: false, license: "AGPL-3.0", fixedVersion: "5.0.0" }));

    expect(warning).toEqual({ kind: "blocked-license", fixedVersion: null });
    expect(isBlocked(warning)).toBe(true);
    expect(warningText(warning!, t)).toBe("SECURITY.LICENSE_NOT_ALLOWED");
  });

  it("low risk or no verdict shows nothing", () => {
    expect(packageWarning(result({ risk: "low", issueCount: 1 }))).toBeNull();
    expect(packageWarning(undefined)).toBeNull();
  });

  it("never uses the advisory text as the message", () => {
    const warning = packageWarning(result({ risk: "high", issueCount: 1 }));

    expect(warningText(warning!, t)).not.toContain("GHSA");
  });

  it("a fixed version equal to the checked one is no fix", () => {
    expect(packageWarning(result({ risk: "high", fixedVersion: "4.17.20" }))?.fixedVersion).toBeNull();
  });
});

describe("uniquePackages", () => {
  it("drops duplicates and empty versions, in a stable order", () => {
    expect(
      uniquePackages([
        { name: "zod", version: "3.0.0" },
        { name: LODASH, version: "4.17.20" },
        { name: "zod", version: "3.0.0" },
        { name: "dayjs", version: "" },
      ]),
    ).toEqual([
      { name: LODASH, version: "4.17.20" },
      { name: "zod", version: "3.0.0" },
    ]);
  });
});
