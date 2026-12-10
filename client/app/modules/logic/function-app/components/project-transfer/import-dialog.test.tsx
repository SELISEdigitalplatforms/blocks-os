import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import {
  createServiceMock,
  settingsFixture,
  workspaceFixture,
} from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IImportPreview } from "@/modules/logic/function-app/components/project-transfer/transfer.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const transfer = vi.hoisted(() => ({
  previewZip: vi.fn(),
  previewProject: vi.fn(),
  getFile: vi.fn(),
  apply: vi.fn(),
  projects: vi.fn(),
  versions: vi.fn(),
}));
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

import { ImportDialog } from "@/modules/logic/function-app/components/project-transfer/import-dialog";
import {
  registerCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";

const CONFLICT = "functions/orders/create-order.ts";
const PRICE = "lib/pricing.ts";
const REFUND = "functions/refund.ts";
const IMPORT_BUTTON = /Import as draft changes/;

const preview: IImportPreview = {
  previewId: "p1",
  expiresAt: new Date(Date.now() + 60_000).toISOString(),
  source: {
    kind: "zip",
    label: "Shop API",
    projectName: "Shop API",
    version: "v7",
    fileName: "shop-api-live-v7.zip",
    fileCount: 3,
  },
  projectName: "Order Hub",
  draftBaseCommitId: null,
  draftVersion: 4,
  files: [
    { path: CONFLICT, status: "changed", conflict: true, additions: 2, deletions: 1 },
    { path: PRICE, status: "changed", conflict: false, additions: 3, deletions: 1 },
    { path: REFUND, status: "new", conflict: false, additions: 5, deletions: 0 },
  ],
  packages: [{ name: "zod", kind: "add", here: null, incoming: "3.23.8" }],
  settings: [
    {
      functionId: "list-orders",
      isNew: false,
      changes: ["access"],
      accessBefore: "signed-in",
      accessAfter: "public",
      accessLooser: true,
      newPermission: null,
    },
  ],
  names: [{ name: "COUPON_TTL", kind: "config", missing: true }],
};

const zip = (name: string, size: number) => {
  const file = new File(["x"], name, { type: "application/zip" });
  Object.defineProperty(file, "size", { value: size });
  return file;
};

const show = (onClose = vi.fn()) => {
  renderWithProviders(
    <MemoryRouter>
      <ImportDialog onClose={onClose} />
    </MemoryRouter>,
  );
  return onClose;
};

const upload = async (file: File) => {
  fireEvent.change(await screen.findByLabelText(/Drop the zip here/), {
    target: { files: [file] },
  });
};

const toReview = async () => {
  transfer.previewZip.mockResolvedValue(preview);
  show();
  await upload(zip("shop-api-live-v7.zip", 1000));
  await userEvent.setup().click(screen.getByRole("button", { name: /Review changes/ }));
  await screen.findByText("Step 2 of 3 · Review");
};

describe("ImportDialog", () => {
  const removers: Array<() => void> = [];
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(workspaceFixture());
    service.current.getSettings.mockResolvedValue(
      settingsFixture({ deployedCommitId: "c1aaaaaaaa" }),
    );
    transfer.getFile.mockImplementation((_: string, path: string) =>
      Promise.resolve({ path, mine: "a\nb\n", incoming: "a\nB\n", base: "a\nb\n" }),
    );
  });
  afterEach(() => {
    removers.splice(0).forEach((remove) => remove());
    vi.clearAllMocks();
  });

  it("Step1_RefusesAZipOver20MbBeforeSending", async () => {
    show();
    await upload(zip("big.zip", 21 * 1024 * 1024));

    expect(await screen.findByRole("alert")).toHaveTextContent("The zip is larger than 20 MB.");
    expect(screen.getByRole("button", { name: /Review changes/ })).toBeDisabled();
    expect(transfer.previewZip).not.toHaveBeenCalled();
  });

  it("Step1_ShowsTheServersRefusal", async () => {
    transfer.previewZip.mockRejectedValue({
      status: 400,
      errors: { code: "FN_BAD_REQUEST", message: "Unsafe path in the zip: '../evil.ts'." },
    });
    show();
    await upload(zip("evil.zip", 1000));
    await userEvent.setup().click(screen.getByRole("button", { name: /Review changes/ }));

    expect(await screen.findByRole("alert")).toHaveTextContent(
      "Unsafe path in the zip: '../evil.ts'.",
    );
  });

  it("Step1_FromAnotherProject_ListsOpenableProjects_AndReviewsTheChosenVersion", async () => {
    transfer.projects.mockResolvedValue([{ projectId: "P2", name: "Shop API", environment: null }]);
    transfer.versions.mockResolvedValue({
      live: { commitId: "c7", number: 7, message: "", authorEmail: null, createdAt: "" },
      versions: [],
    });
    transfer.previewProject.mockResolvedValue(preview);
    show();
    const user = userEvent.setup();

    await user.click(await screen.findByRole("button", { name: /From another project/ }));
    await user.click(await screen.findByRole("combobox", { name: "Project" }));
    await user.click(await screen.findByRole("option", { name: "Shop API" }));
    await waitFor(() => expect(transfer.versions).toHaveBeenCalledWith("P2"));
    await user.click(screen.getByRole("button", { name: /Review changes/ }));

    await waitFor(() => expect(transfer.previewProject).toHaveBeenCalledWith("P2", "live"));
  });

  it("Review_ShowsTabCounts_SummaryAndViewedProgress", async () => {
    await toReview();

    const tabs = screen.getByRole("tablist");
    expect(within(tabs).getByRole("tab", { name: /Files changed\s*3/ })).toBeInTheDocument();
    expect(within(tabs).getByRole("tab", { name: /Packages\s*1/ })).toBeInTheDocument();
    expect(within(tabs).getByRole("tab", { name: /Function settings\s*1/ })).toBeInTheDocument();
    expect(
      within(tabs).getByRole("tab", { name: /Config & secret names\s*1 missing/ }),
    ).toBeInTheDocument();
    expect(within(tabs).getByRole("tab", { name: /Conflicts\s*1/ })).toBeInTheDocument();
    expect(screen.getByText("+10")).toBeInTheDocument();
    expect(screen.getByText("Viewed 0 / 3")).toBeInTheDocument();

    const card = document.getElementById(`import-file-${PRICE}`) as HTMLElement;
    await userEvent.setup().click(within(card).getByRole("switch", { name: "Viewed" }));
    expect(screen.getByText("Viewed 1 / 3")).toBeInTheDocument();
  });

  it("Review_ImportIsBlockedUntilTheConflictIsResolved_AndSendsIncludeAndResolution", async () => {
    transfer.apply.mockResolvedValue({
      version: 5,
      added: 0,
      changed: 2,
      removed: 0,
      conflictsResolved: 1,
      toEdit: [],
      packages: ["zod"],
      findings: 0,
    });
    await toReview();
    const user = userEvent.setup();

    expect(screen.getByRole("button", { name: IMPORT_BUTTON })).toBeDisabled();
    expect(screen.getByText("1 conflict to resolve")).toBeInTheDocument();

    const refund = document.getElementById(`import-file-${REFUND}`) as HTMLElement;
    await user.click(within(refund).getByRole("switch", { name: "Include" }));
    const conflict = document.getElementById(`import-file-${CONFLICT}`) as HTMLElement;
    await user.click(within(conflict).getByRole("button", { name: "Take incoming" }));
    await user.click(screen.getByRole("button", { name: IMPORT_BUTTON }));

    await waitFor(() => expect(transfer.apply).toHaveBeenCalled());
    const [previewId, request] = transfer.apply.mock.calls[0];
    expect(previewId).toBe("p1");
    expect(request.files).toContainEqual({ path: REFUND, include: false });
    expect(request.files).toContainEqual({ path: CONFLICT, include: true, resolution: "incoming" });
    expect(request.packages).toEqual([{ name: "zod", take: true }]);
  });

  it("Done_ShowsTheSummaryTodosAndLinks", async () => {
    const scm = vi.fn();
    const deploy = vi.fn();
    removers.push(
      registerCommand(WORKBENCH_COMMANDS.SHOW_VIEW, scm),
      registerCommand(WORKBENCH_COMMANDS.DEPLOY, deploy),
    );
    transfer.apply.mockResolvedValue({
      version: 5,
      added: 1,
      changed: 2,
      removed: 0,
      conflictsResolved: 1,
      toEdit: [],
      packages: ["zod"],
      findings: 0,
    });
    await toReview();
    const user = userEvent.setup();
    const conflict = document.getElementById(`import-file-${CONFLICT}`) as HTMLElement;
    await user.click(within(conflict).getByRole("button", { name: "Keep mine" }));
    await user.click(screen.getByRole("button", { name: IMPORT_BUTTON }));

    expect((await screen.findAllByText("Imported as draft changes")).length).toBeGreaterThan(0);
    expect(screen.getByText("Set config COUPON_TTL")).toBeInTheDocument();
    expect(
      screen.getByText("list-orders is now public: check it is meant to be"),
    ).toBeInTheDocument();
    expect(
      screen.getByText("Undo: discard these draft changes in Source Control."),
    ).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Review in Source Control" }));
    expect(scm).toHaveBeenCalledWith("scm");
  });
});
