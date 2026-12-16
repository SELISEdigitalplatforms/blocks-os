import type { ReactElement } from "react";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { TransferImportPreview } from "@/components/data-transfer/transfer-import";
import { TransferImportDialog } from "@/components/data-transfer/transfer-import-dialog";

const api = { upload: vi.fn(), preview: vi.fn(), apply: vi.fn() };

const answer = (): TransferImportPreview<unknown> =>
  ({
    fileId: "file-1",
    contentHash: "hash-1",
    format: "blocks.localization.languages-modules",
    schemaVersion: 1,
    isLegacy: false,
    exportedAt: "2026-12-10T08:00:00Z",
    source: { environment: "dev", projectName: "Shop" },
    items: [],
    secretNames: [],
    maskedValues: [],
    mode: "CreateOrUpdate",
    rowChoice: "TickOnly",
    rows: [
      { key: "0", name: "common", status: "new", warnings: [], fields: [{ field: "secret" }] },
      {
        key: "1",
        name: "German",
        status: "changed",
        currentHash: "h1",
        changes: [{ field: "languageName", mine: "German", incoming: "Deutsch" }],
        warnings: [],
        fields: [],
      },
      { key: "2", name: "English", status: "same", warnings: [], fields: [] },
      {
        key: "3",
        name: "Bad",
        status: "blocked",
        reasonCode: "DUPLICATE_IN_FILE",
        warnings: [],
        fields: [],
      },
    ],
  }) as unknown as TransferImportPreview<unknown>;

const renderDialog = (ui: ReactElement) =>
  render(<QueryClientProvider client={new QueryClient()}>{ui}</QueryClientProvider>);

const pickFile = async (user: ReturnType<typeof userEvent.setup>) => {
  const file = new File(["{}"], "localization.json", { type: "application/json" });
  await user.upload(screen.getByLabelText("Export file"), file);
  return file;
};

describe("TransferImportDialog", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    api.upload.mockResolvedValue({ fileId: "file-1", fileVersionId: "v1" });
    api.preview.mockResolvedValue(answer());
    api.apply.mockResolvedValue({ jobId: "job-1", status: "Queued" });
  });

  it("uploads, previews the stored file and ticks only the new and changed rows", async () => {
    const user = userEvent.setup();
    renderDialog(<TransferImportDialog open onOpenChange={vi.fn()} title="Import" api={api} />);

    const file = await pickFile(user);

    expect(api.upload).toHaveBeenCalledWith(file);
    expect(api.preview).toHaveBeenCalledWith({ fileId: "file-1", fileVersionId: "v1" });
    const rows = await screen.findByTestId("transfer-import-rows");
    const boxes = within(rows).getAllByRole("checkbox");
    expect(boxes.map((box) => box.getAttribute("data-state"))).toEqual([
      "checked",
      "checked",
      "unchecked",
      "unchecked",
    ]);
    expect(boxes[2]).toBeDisabled();
    expect(boxes[3]).toBeDisabled();
  });

  it("applies the ticked rows with their action, hash and typed secrets, then closes", async () => {
    const user = userEvent.setup();
    const onOpenChange = vi.fn();
    const onStarted = vi.fn();
    renderDialog(
      <TransferImportDialog
        open
        onOpenChange={onOpenChange}
        title="Import"
        api={api}
        onStarted={onStarted}
      />,
    );
    await pickFile(user);
    await user.type(await screen.findByLabelText("New value for secret (optional)"), "s3cret");

    await user.click(screen.getByRole("button", { name: /^Import \(/ }));

    await waitFor(() =>
      expect(api.apply).toHaveBeenCalledWith({
        fileId: "file-1",
        contentHash: "hash-1",
        rows: [
          { key: "0", action: "create", currentHash: undefined, fields: { secret: "s3cret" } },
          { key: "1", action: "update", currentHash: "h1", fields: undefined },
        ],
      }),
    );
    expect(onStarted).toHaveBeenCalled();
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("an unticked row is left out and with nothing ticked Import is off", async () => {
    const user = userEvent.setup();
    renderDialog(<TransferImportDialog open onOpenChange={vi.fn()} title="Import" api={api} />);
    await pickFile(user);
    const boxes = within(await screen.findByTestId("transfer-import-rows")).getAllByRole(
      "checkbox",
    );

    await user.click(boxes[0]);
    await user.click(boxes[1]);

    expect(screen.getByRole("button", { name: /^Import \(/ })).toBeDisabled();
  });

  it("a file changed after the review shows the error and reviews the stored file again", async () => {
    const user = userEvent.setup();
    api.apply.mockRejectedValue({ errors: { code: "CHANGED_AFTER_PREVIEW" } });
    renderDialog(<TransferImportDialog open onOpenChange={vi.fn()} title="Import" api={api} />);
    await pickFile(user);
    await screen.findByTestId("transfer-import-rows");

    await user.click(screen.getByRole("button", { name: /^Import \(/ }));

    await waitFor(() => expect(api.preview).toHaveBeenCalledTimes(2));
    expect(api.preview).toHaveBeenLastCalledWith({ fileId: "file-1" });
  });

  it("a failed preview can be retried without uploading again", async () => {
    const user = userEvent.setup();
    api.preview.mockRejectedValueOnce({ errors: { code: "STORAGE_FAILED" } });
    renderDialog(<TransferImportDialog open onOpenChange={vi.fn()} title="Import" api={api} />);
    await pickFile(user);

    await user.click(await screen.findByRole("button", { name: /retry/i }));

    expect(await screen.findByTestId("transfer-import-rows")).toBeInTheDocument();
    expect(api.upload).toHaveBeenCalledTimes(1);
  });

  it("a changed row opens its field changes with the value here and in the file", async () => {
    const user = userEvent.setup();
    renderDialog(<TransferImportDialog open onOpenChange={vi.fn()} title="Import" api={api} />);
    await pickFile(user);
    await screen.findByTestId("transfer-import-rows");

    await user.click(screen.getByRole("button", { name: /1 changes/ }));
    const diff = screen.getByTestId("transfer-import-diff");
    await user.click(within(diff).getByRole("button", { name: /languageName/ }));

    expect(within(diff).getAllByText("German").length).toBeGreaterThan(0);
    expect(within(diff).getByText("Deutsch")).toBeInTheDocument();
  });
});
