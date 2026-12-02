import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IMigrationReport } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));

import { MigrateDialog } from "@/modules/logic/function-app/components/migrate-dialog/migrate-dialog";

const report = (patch: Partial<IMigrationReport> = {}): IMigrationReport => ({
  functions: [
    { oldId: "o1", name: "create-order", newId: "create-order", file: "functions/create-order.ts", warnings: [] },
    { oldId: "o2", name: "nightly-report", newId: "nightly-report", file: "functions/nightly-report.ts", warnings: ["CommonJS: // @ts-nocheck added; change module.exports to export default"] },
  ],
  packages: { axios: "1.7.4", mongodb: "6.12.0" },
  conflicts: [{ package: "axios", versions: ["1.6.0", "1.7.4"], chosen: "1.7.4" }],
  warnings: ["PAYMENT_API_KEY is read but not set in this environment."],
  dryRun: true,
  commitId: null,
  runtimeSwitched: false,
  ...patch,
});

const onOpenChange = vi.fn();
const CREATE = "Import";

describe("MigrateDialog", () => {
  beforeEach(() => {
    onOpenChange.mockReset();
    service.current = createServiceMock();
  });

  it("opens with a dry run report: files, nocheck files, merged packages, version conflicts, warnings", async () => {
    service.current.migrate.mockResolvedValue(report());
    renderWithProviders(<MigrateDialog open onOpenChange={onOpenChange} />);

    expect(await screen.findByText("Converted files (2)")).toBeVisible();
    expect(service.current.migrate).toHaveBeenCalledWith(true, undefined);
    expect(screen.getByText("functions/nightly-report.ts")).toBeVisible();
    expect(screen.getByText("2 packages")).toBeVisible();
    expect(screen.getByText("two versions: 1.6.0 and 1.7.4 — using 1.7.4")).toBeVisible();
    expect(screen.getByText("PAYMENT_API_KEY is read but not set in this environment.")).toBeVisible();
  });

  it("Import runs the real migration once and shows the result", async () => {
    service.current.migrate.mockResolvedValueOnce(report()).mockResolvedValueOnce(report({ dryRun: false, commitId: "c0ffee1234" }));
    renderWithProviders(<MigrateDialog open onOpenChange={onOpenChange} />);
    fireEvent.click(await screen.findByRole("button", { name: CREATE }));

    await waitFor(() => expect(service.current.migrate).toHaveBeenLastCalledWith(false, undefined));
    expect(await screen.findByText("2 functions imported")).toBeVisible();
    expect(service.current.migrate).toHaveBeenCalledTimes(2);
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("a workspace that is not empty is refused and nothing closes", async () => {
    service.current.migrate
      .mockResolvedValueOnce(report())
      .mockRejectedValueOnce({ status: 409, errors: { code: "FN_CONFLICT", message: "The workspace already has commits." } });
    renderWithProviders(<MigrateDialog open onOpenChange={onOpenChange} />);
    fireEvent.click(await screen.findByRole("button", { name: CREATE }));

    await waitFor(() => expect(service.current.migrate).toHaveBeenCalledTimes(2));
    expect(onOpenChange).not.toHaveBeenCalledWith(false);
  });

  it("a tenant without old functions cannot create an empty first commit", async () => {
    service.current.migrate.mockResolvedValue(report({ functions: [], packages: {}, conflicts: [], warnings: [] }));
    renderWithProviders(<MigrateDialog open onOpenChange={onOpenChange} />);
    expect(await screen.findByText("There are no existing functions to import.")).toBeVisible();
    expect(screen.getByRole("button", { name: CREATE })).toBeDisabled();
  });
});
