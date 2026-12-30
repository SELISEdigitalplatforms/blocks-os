import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import {
  createServiceMock,
  settingsFixture,
  workspaceFixture,
} from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const transfer = vi.hoisted(() => ({ exportSummary: vi.fn(), exportZip: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/components/project-transfer/transfer.service", () => ({
  transferService: transfer,
}));

import { ExportDialog } from "@/modules/logic/function-app/components/project-transfer/export-dialog";

const LIVE = "c-live-aaaa";

const show = (onClose = vi.fn()) => {
  renderWithProviders(
    <MemoryRouter>
      <ExportDialog onClose={onClose} />
    </MemoryRouter>,
  );
  return onClose;
};

describe("ExportDialog", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({
        files: [{ path: "functions/orders.ts", hash: "h", size: 1, status: "modified" }],
      }),
    );
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: LIVE }));
    service.current.getHistory.mockResolvedValue({
      items: [
        {
          id: LIVE,
          parentId: null,
          mergeBaseId: null,
          authorId: "u1",
          authorEmail: "nadia@example.com",
          message: "Fix VAT",
          createdAt: new Date().toISOString(),
          fileCount: 3,
        },
      ],
      totalCount: 12,
    });
    transfer.exportSummary.mockImplementation((version: string) =>
      Promise.resolve({
        fileName: `order-hub-${version}-2026-12-10.zip`,
        source: version,
        commitId: null,
        version: null,
        fileCount: 3,
        totalBytes: 49_000,
      }),
    );
    transfer.exportZip.mockResolvedValue(new Blob(["zip"]));
    globalThis.URL.createObjectURL = vi.fn(() => "blob:x");
    globalThis.URL.revokeObjectURL = vi.fn();
  });

  it("StartsOnTheDraft_WithItsChangeCount_FileNameAndSize_AndTheValuesNote", async () => {
    show();

    expect(await screen.findByText("order-hub-draft-2026-12-10.zip · ~48 KB")).toBeInTheDocument();
    expect(screen.getByText("(1 change not deployed)")).toBeInTheDocument();
    expect(
      screen.getByText(/Values of config and secrets never leave the project/),
    ).toBeInTheDocument();
    expect(transfer.exportSummary).toHaveBeenCalledWith("draft");
  });

  it("PickingLive_AsksForTheLiveSummary_AndDownloadSendsThatVersion", async () => {
    const onClose = show();
    const user = userEvent.setup();

    await user.click(await screen.findByRole("radio", { name: /Live/ }));
    await screen.findByText("order-hub-live-2026-12-10.zip · ~48 KB");
    await user.click(screen.getByRole("button", { name: /Download zip/ }));

    await waitFor(() => expect(transfer.exportZip).toHaveBeenCalledWith("live"));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(screen.getByRole("radio", { name: /Live · v12/ })).toBeInTheDocument();
  });

  it("ARefusedSummary_ShowsTheServerReason_AndDownloadStaysOff", async () => {
    transfer.exportSummary.mockRejectedValue({
      status: 404,
      errors: {
        code: "FN_NOT_FOUND",
        message: "Nothing is live yet. Export the draft or a saved version.",
      },
    });
    show();

    expect(
      await screen.findByText("Nothing is live yet. Export the draft or a saved version."),
    ).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Download zip/ })).toBeDisabled();
  });
});
