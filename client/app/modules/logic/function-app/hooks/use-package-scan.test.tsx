import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";

const scan = vi.hoisted(() => ({ scanPackages: vi.fn(), getCommitScan: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/security-scan.service", () => ({ securityScanService: scan }));
const toasts = vi.hoisted(() => ({ showErrorToast: vi.fn(), showInfoToast: vi.fn(), showSuccessToast: vi.fn() }));
vi.mock("@/hooks/use-toast", () => toasts);

import { checkBeforeAdd } from "@/modules/logic/function-app/hooks/use-package-scan";
import { PackageRiskNote } from "@/modules/logic/function-app/components/packages/package-risk-note";

const NAME = "left-pad";
const VERSION = "1.0.0";
const verdict = (overrides: object) => ({
  status: "done",
  results: [{ name: NAME, version: VERSION, risk: "none", issueCount: 0, licenseAllowed: true, blocked: false, ...overrides }],
});

describe("checkBeforeAdd", () => {
  beforeEach(() => {
    scan.scanPackages.mockReset();
    Object.values(toasts).forEach((toast) => toast.mockReset());
  });

  it("a blocked package is not added and the person is told why", async () => {
    scan.scanPackages.mockResolvedValue(verdict({ blocked: true, licenseAllowed: false }));

    expect(await checkBeforeAdd(NAME, VERSION)).toBe(false);
    expect(toasts.showErrorToast).toHaveBeenCalledTimes(1);
  });

  it("a risky package is still added, with a warning", async () => {
    scan.scanPackages.mockResolvedValue(verdict({ risk: "high", issueCount: 1, fixedVersion: "1.0.1" }));

    expect(await checkBeforeAdd(NAME, VERSION)).toBe(true);
    expect(toasts.showInfoToast).toHaveBeenCalledTimes(1);
  });

  it("a check that cannot answer never blocks the add", async () => {
    scan.scanPackages.mockRejectedValue({ status: 503 });

    expect(await checkBeforeAdd(NAME, VERSION)).toBe(true);
    expect(toasts.showErrorToast).not.toHaveBeenCalled();
  });
});

describe("PackageRiskNote", () => {
  it("'Use X' switches to the fixed version", () => {
    const onUse = vi.fn();
    render(<PackageRiskNote warning={{ kind: "high-risk", fixedVersion: "1.0.1" }} onUse={onUse} />);

    fireEvent.click(screen.getByRole("button"));

    expect(onUse).toHaveBeenCalledWith("1.0.1");
  });

  it("a blocked package offers no other version", () => {
    render(<PackageRiskNote warning={{ kind: "blocked-license", fixedVersion: null }} onUse={vi.fn()} />);

    expect(screen.getByTestId("package-risk-note")).toBeTruthy();
    expect(screen.queryByRole("button")).toBeNull();
  });
});
