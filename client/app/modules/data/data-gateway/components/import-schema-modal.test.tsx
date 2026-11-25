import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { HttpError } from "@/modules/data/lib/http";
import {
  examplePreview,
  legacyPreviewWithIndexDrop,
  previewRow,
} from "@/modules/data/data-gateway/components/import-schema/fixtures";

const mocks = vi.hoisted(() => ({
  showErrorToast: vi.fn(),
  getPresignedUrl: vi.fn(),
  uploadFileMutate: vi.fn(),
  importSchemaFile: vi.fn(),
  previewSchemaImport: vi.fn(),
  getFileByFileId: vi.fn(),
  runtimeUrl: { value: "" },
}));

vi.mock("@/modules/data/data-gateway/hooks/use-configuration", () => ({
  useImportSchemaFile: () => ({ mutateAsync: mocks.importSchemaFile, isPending: false }),
  usePreviewSchemaImport: () => ({ mutateAsync: mocks.previewSchemaImport, isPending: false }),
}));

vi.mock("@/modules/data/storage/hooks/use-storage-file", () => ({
  useGetPreSignedUrlForUpload: () => ({ mutateAsync: mocks.getPresignedUrl, isPending: false }),
  useUploadFile: () => ({ mutateAsync: mocks.uploadFileMutate, isPending: false }),
}));

vi.mock("@/modules/data/storage/services/storage.service", () => ({
  storageService: { file: { getFileByFileId: (...a: unknown[]) => mocks.getFileByFileId(...a) } },
}));

vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: (...a: unknown[]) => mocks.showErrorToast(...a),
  showSuccessToast: vi.fn(),
}));

vi.mock("@/lib/runtime-env", () => ({ getRuntimeEnv: () => mocks.runtimeUrl.value }));

import ImportSchemaModal from "@/modules/data/data-gateway/components/import-schema-modal";

const failure = (status: number, entries: { propertyName: string; errorMessage: string }[] = []) =>
  new HttpError(status, { errors: entries as never });

function renderModal() {
  const onClose = vi.fn();
  render(
    <Dialog open onOpenChange={vi.fn()}>
      <ImportSchemaModal projectKey="pk" onClose={onClose} />
    </Dialog>,
  );
  return { onClose };
}

async function chooseFile(user: ReturnType<typeof userEvent.setup>) {
  const input = document.querySelector('input[type="file"]') as HTMLInputElement;
  await user.upload(input, new File(['{"a":1}'], "schema.json", { type: "application/json" }));
  await waitFor(() =>
    expect(screen.getByRole("button", { name: "Review changes" })).not.toBeDisabled(),
  );
}

/** Chooses a file and opens the review of `preview`. */
async function openReview(user: ReturnType<typeof userEvent.setup>, preview = examplePreview()) {
  mocks.previewSchemaImport.mockResolvedValue({ isSuccess: true, data: preview });
  await chooseFile(user);
  await user.click(screen.getByRole("button", { name: "Review changes" }));
  await screen.findByTestId("import-review-summary");
}

const row = (name: string) =>
  screen.getAllByTestId("import-review-row").find((el) => el.dataset.schema === name)!;
const checkbox = (name: string) => screen.getByRole("checkbox", { name });

const sendNotification = (payload: Record<string, unknown>) =>
  act(() => {
    window.dispatchEvent(
      new CustomEvent("schema-import", {
        detail: { message: { denormalizedPayload: JSON.stringify(payload) } },
      }),
    );
  });

describe("ImportSchemaModal", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mocks.runtimeUrl.value = "";
    mocks.getPresignedUrl.mockResolvedValue({
      isSuccess: true,
      fileId: "f1",
      uploadUrl: "u",
      requiredHeaders: { "x-ms-blob-type": "BlockBlob" },
    });
    mocks.uploadFileMutate.mockResolvedValue(undefined);
    mocks.getFileByFileId.mockResolvedValue({ itemId: "f1", url: "url" });
    mocks.importSchemaFile.mockResolvedValue({ isSuccess: true });
  });

  it("opens on Choose file with the uploader and a disabled Review changes button (H1)", () => {
    renderModal();
    const steps = screen.getByRole("list", { name: "Import steps" });
    expect(within(steps).getByText("Choose file").closest("li")).toHaveAttribute(
      "aria-current",
      "step",
    );
    expect(within(steps).getByText("Review changes")).toBeInTheDocument();
    expect(within(steps).getByText("Done")).toBeInTheDocument();
    expect(screen.getByText("JSON Format")).toBeInTheDocument();
    expect(screen.getByText(/Click to upload/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Review changes" })).toBeDisabled();
  });

  it("calls onClose from the Cancel button", async () => {
    const user = userEvent.setup();
    const { onClose } = renderModal();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onClose).toHaveBeenCalled();
  });

  it("shows an error toast when the template cannot be downloaded", async () => {
    const user = userEvent.setup();
    renderModal();
    await user.click(screen.getByRole("button", { name: /Template/ }));
    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({ errors: "Failed to download template" }),
    );
  });

  it("downloads the JSON template when a URL is configured", async () => {
    mocks.runtimeUrl.value = "https://example.com/template.json";
    const user = userEvent.setup();
    const fetchSpy = vi
      .spyOn(globalThis, "fetch")
      .mockResolvedValue({ ok: true, blob: async () => new Blob(["{}"]) } as Response);
    const createObjectURL = vi.fn(() => "blob:x");
    const revokeObjectURL = vi.fn();
    (window.URL as unknown as { createObjectURL: unknown }).createObjectURL = createObjectURL;
    (window.URL as unknown as { revokeObjectURL: unknown }).revokeObjectURL = revokeObjectURL;
    const clickSpy = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});

    renderModal();
    await user.click(screen.getByRole("button", { name: /Template/ }));
    await waitFor(() => expect(fetchSpy).toHaveBeenCalled());
    expect(createObjectURL).toHaveBeenCalled();
    expect(clickSpy).toHaveBeenCalled();
    expect(revokeObjectURL).toHaveBeenCalled();
    fetchSpy.mockRestore();
    clickSpy.mockRestore();
  });

  it("uploads the file, previews it once and shows one row per schema with its status (H2, H4, C1)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);

    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
    expect(mocks.uploadFileMutate).toHaveBeenCalledWith(
      expect.objectContaining({ url: "u", headers: { "x-ms-blob-type": "BlockBlob" } }),
    );
    expect(mocks.previewSchemaImport).toHaveBeenCalledTimes(1);
    expect(mocks.previewSchemaImport).toHaveBeenCalledWith({ fileId: "f1" });
    expect(mocks.importSchemaFile).not.toHaveBeenCalled();

    expect(screen.getByTestId("import-review-summary")).toHaveTextContent(
      "4 schemas: 1 new, 1 changed, 1 unchanged, 1 blocked",
    );
    expect(within(row("Order")).getByTestId("import-status-chip")).toHaveTextContent("Changed");
    expect(within(row("Customer")).getByTestId("import-status-chip")).toHaveTextContent("New");
    expect(within(row("Tag")).getByTestId("import-status-chip")).toHaveTextContent("Unchanged");
    expect(within(row("Old")).getByTestId("import-status-chip")).toHaveTextContent("Blocked");

    // Example 1: three ticked, Old disabled with its reason and messages.
    expect(checkbox("Order")).toHaveAttribute("aria-checked", "true");
    expect(checkbox("Customer")).toHaveAttribute("aria-checked", "true");
    expect(checkbox("Tag")).toHaveAttribute("aria-checked", "true");
    expect(checkbox("Old")).toHaveAttribute("aria-checked", "false");
    expect(checkbox("Old")).toBeDisabled();
    expect(
      within(row("Old")).getByText("More than one schema in this project matches it."),
    ).toBeInTheDocument();
    expect(
      within(row("Old")).getByText("Two schemas use the collection old_items."),
    ).toBeInTheDocument();
    expect(within(row("Order")).getByText("Requires: Customer")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Import 3 schemas" })).toBeEnabled();

    // The step changed: focus is on its heading (C13).
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Review changes");
    expect(screen.getByTestId("import-step-heading")).toHaveFocus();
  });

  it("expands a Changed row to its changes by group, with current and incoming values (H3)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);

    // Collapsed rows render no change list; only Changed rows can expand.
    expect(screen.queryByTestId("import-review-change")).not.toBeInTheDocument();
    expect(
      within(row("Customer")).queryByRole("button", { name: /changes for/ }),
    ).not.toBeInTheDocument();

    const expander = within(row("Order")).getByRole("button", { name: "Show changes for Order" });
    expect(expander).toHaveAttribute("aria-expanded", "false");
    expander.focus();
    await user.keyboard("{Enter}");

    expect(
      within(row("Order")).getByRole("button", { name: "Hide changes for Order" }),
    ).toHaveAttribute("aria-expanded", "true");
    const fields = screen.getByTestId("import-review-group-fields");
    expect(within(fields).getByText("Fields and access")).toBeInTheDocument();
    expect(within(fields).getByText("Field total: type")).toBeInTheDocument();
    expect(within(fields).getByText("Int")).toBeInTheDocument();
    expect(within(fields).getByText("Float")).toBeInTheDocument();
    const policies = screen.getByTestId("import-review-group-policies");
    expect(within(policies).getByText("Row-level policy p1 (READ)")).toBeInTheDocument();
    expect(within(policies).getByText("Added")).toBeInTheDocument();
    // Added shows only the incoming value.
    expect(within(policies).getByText("Incoming (file)")).toBeInTheDocument();
    expect(within(policies).queryByText("Mine (here now)")).not.toBeInTheDocument();
    expect(screen.queryByTestId("import-review-group-validations")).not.toBeInTheDocument();
    expect(screen.queryByTestId("import-review-group-indexes")).not.toBeInTheDocument();
  });

  it("unticks the rows that require an unticked schema and announces it (C6, example 2)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);

    checkbox("Customer").focus();
    await user.keyboard(" ");

    expect(checkbox("Customer")).toHaveAttribute("aria-checked", "false");
    expect(checkbox("Order")).toHaveAttribute("aria-checked", "false");
    expect(screen.getByTestId("import-review-announcement")).toHaveAttribute("role", "status");
    expect(screen.getByTestId("import-review-announcement")).toHaveTextContent(
      "Also unselected: Order",
    );
    expect(screen.getByRole("button", { name: "Import 1 schema" })).toBeEnabled();
  });

  it("ticks the schemas a ticked row requires and announces it (H5)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    await user.click(checkbox("Customer"));
    await user.click(checkbox("Order"));

    expect(checkbox("Customer")).toHaveAttribute("aria-checked", "true");
    expect(screen.getByTestId("import-review-announcement")).toHaveTextContent(
      "Also selected: Customer",
    );
    expect(screen.getByRole("button", { name: "Import 3 schemas" })).toBeEnabled();
  });

  it("disables Import when no row is ticked (C2)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    await user.click(checkbox("Customer"));
    await user.click(checkbox("Tag"));

    expect(screen.getByRole("button", { name: "Import 0 schemas" })).toBeDisabled();
  });

  it("sends fileId, contentHash and the ticked schemas with their fingerprints once, then waits for its notification (H6, H7, C11)", async () => {
    let settle: (value: unknown) => void = () => {};
    mocks.importSchemaFile.mockReturnValue(new Promise((resolve) => (settle = resolve)));
    const user = userEvent.setup();
    const { onClose } = renderModal();
    await openReview(user);
    await user.click(checkbox("Tag"));

    const button = screen.getByRole("button", { name: "Import 2 schemas" });
    await user.click(button);
    expect(button).toBeDisabled();
    await user.click(button);
    expect(mocks.importSchemaFile).toHaveBeenCalledTimes(1);

    const payload = mocks.importSchemaFile.mock.calls[0][0];
    expect(payload).toEqual({
      messageCoRelationId: expect.any(String),
      fileId: "f1",
      projectKey: "pk",
      contentHash: "hash-1",
      items: [
        { schemaName: "Order", expectedFingerprint: "fp-order" },
        { schemaName: "Customer", expectedFingerprint: null },
      ],
    });

    await act(async () => settle({ isSuccess: true }));
    expect(await screen.findByTestId("import-started")).toHaveTextContent("Import started");
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Done");

    // Another import's notification is not this dialog's result.
    sendNotification({ IsSuccess: true, CorrelationId: "other", Created: ["X"] });
    expect(screen.getByTestId("import-started")).toBeInTheDocument();

    sendNotification({
      IsSuccess: true,
      CorrelationId: payload.messageCoRelationId,
      Created: ["Customer"],
      Updated: ["Order"],
      Unchanged: ["Tag"],
      Skipped: [
        { SchemaName: "Late", Reason: "changedAfterPreview" },
        { SchemaName: "Old", Reason: "blocked:ambiguousMatch" },
      ],
      FailedIndexes: [
        { SchemaName: "Order", IndexName: "email_1", Reason: "UNIQUE_INDEX_CONFLICT" },
      ],
    });

    expect(
      within(screen.getByTestId("import-result-created")).getByText("Customer"),
    ).toBeInTheDocument();
    expect(
      within(screen.getByTestId("import-result-updated")).getByText("Order"),
    ).toBeInTheDocument();
    expect(
      within(screen.getByTestId("import-result-unchanged")).getByText("Tag"),
    ).toBeInTheDocument();
    const skipped = screen.getByTestId("import-result-skipped");
    expect(within(skipped).getByText("Late: Changed after preview")).toBeInTheDocument();
    expect(
      within(skipped).getByText("Old: More than one schema in this project matches it."),
    ).toBeInTheDocument();
    expect(screen.getByTestId("import-result-failed-indexes")).toHaveTextContent(
      /^Failed indexesOrder, index email_1: /,
    );

    // The footer's Close (the dialog's own X button is named Close too).
    await user.click(screen.getAllByRole("button", { name: "Close" })[0]);
    expect(onClose).toHaveBeenCalled();
  });

  it("shows a failed import's errors on Done", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    await user.click(screen.getByRole("button", { name: "Import 3 schemas" }));
    await screen.findByTestId("import-started");
    const { messageCoRelationId } = mocks.importSchemaFile.mock.calls[0][0];

    sendNotification({
      IsSuccess: false,
      CorrelationId: messageCoRelationId,
      Errors: ["Document[0]: bad."],
    });

    expect(screen.getByTestId("import-failed")).toHaveTextContent("The import failed");
    expect(screen.getByText("Document[0]: bad.")).toBeInTheDocument();
  });

  it("on 409 shows the changed-after-review toast and runs the review again, keeping ticks (C3, example 3)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    await user.click(checkbox("Tag"));
    mocks.importSchemaFile.mockRejectedValueOnce(
      failure(409, [{ propertyName: "Order", errorMessage: "SCHEMA_CHANGED_AFTER_PREVIEW" }]),
    );
    const refreshed = examplePreview();
    refreshed.rows[0] = { ...refreshed.rows[0], currentFingerprint: "fp-order-2" };
    mocks.previewSchemaImport.mockResolvedValueOnce({ isSuccess: true, data: refreshed });

    await user.click(screen.getByRole("button", { name: "Import 2 schemas" }));

    await waitFor(() => expect(mocks.previewSchemaImport).toHaveBeenCalledTimes(2));
    expect(mocks.previewSchemaImport).toHaveBeenLastCalledWith({ fileId: "f1" });
    expect(mocks.showErrorToast).toHaveBeenCalledWith({
      errors: "The schemas changed after your review. Review the new changes.",
    });
    expect(screen.getByTestId("import-review-summary")).toBeInTheDocument();
    expect(checkbox("Tag")).toHaveAttribute("aria-checked", "false");
    expect(checkbox("Order")).toHaveAttribute("aria-checked", "true");

    // The next Import sends the latest fingerprint.
    await user.click(screen.getByRole("button", { name: "Import 2 schemas" }));
    expect(mocks.importSchemaFile).toHaveBeenCalledTimes(2);
    expect(mocks.importSchemaFile.mock.calls[1][0].items[0]).toEqual({
      schemaName: "Order",
      expectedFingerprint: "fp-order-2",
    });
  });

  it("on a refused selection shows the inline error above the list and runs the review again (C4)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    mocks.importSchemaFile.mockRejectedValueOnce(
      failure(400, [{ propertyName: "Order", errorMessage: "Customer" }]),
    );

    await user.click(screen.getByRole("button", { name: "Import 3 schemas" }));

    const error = await screen.findByTestId("import-review-error");
    expect(error).toHaveTextContent("Some selected schemas need schemas that are not selected.");
    expect(error).toHaveTextContent("Order requires Customer");
    await waitFor(() => expect(mocks.previewSchemaImport).toHaveBeenCalledTimes(2));
    expect(mocks.showErrorToast).not.toHaveBeenCalled();
  });

  it.each([
    [failure(413), "The file is larger than 5 MB."],
    [failure(404), "The uploaded file could not be found. Choose it again."],
    [
      failure(400, [{ propertyName: "File", errorMessage: "Document[0]: Fields is required." }]),
      "This file is not a schema export file.",
    ],
  ])(
    "keeps Choose file with an inline error and the file when the preview fails (C5, example 5)",
    async (error, text) => {
      mocks.previewSchemaImport.mockRejectedValue(error);
      const user = userEvent.setup();
      renderModal();
      await chooseFile(user);
      await user.click(screen.getByRole("button", { name: "Review changes" }));

      expect(await screen.findByTestId("import-file-error")).toHaveTextContent(text);
      expect(screen.getByText("schema.json")).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Review changes" })).toBeEnabled();
      expect(screen.queryByTestId("import-review-summary")).not.toBeInTheDocument();
      expect(mocks.showErrorToast).not.toHaveBeenCalled();
    },
  );

  it("shows index warnings on the row and still allows Import (H8, C14), and every index drop as removed (H12)", async () => {
    const preview = legacyPreviewWithIndexDrop();
    preview.rows.push(
      previewRow({
        schemaName: "Dup",
        status: "new",
        warnings: [{ index: "ux_code", code: "duplicates" }],
      }),
    );
    const user = userEvent.setup();
    renderModal();
    await openReview(user, preview);

    expect(
      within(row("Person")).getByText("Could not check duplicates for unique index code_1"),
    ).toBeInTheDocument();
    expect(
      within(row("Dup")).getByText("Unique index ux_code will fail: duplicate values exist"),
    ).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Import 2 schemas" })).toBeEnabled();

    await user.click(
      within(row("Person")).getByRole("button", { name: "Show changes for Person" }),
    );
    const indexes = screen.getByTestId("import-review-group-indexes");
    expect(within(indexes).getByText("Index email_1")).toBeInTheDocument();
    expect(within(indexes).getByText("Removed")).toBeInTheDocument();
    expect(within(indexes).getByText("Mine (here now)")).toBeInTheDocument();
    expect(within(indexes).queryByText("Incoming (file)")).not.toBeInTheDocument();
    expect(within(indexes).getByText(/"name":"email_1"/)).toBeInTheDocument();
    expect(
      within(screen.getByTestId("import-review-group-fields")).getByText("Field email: unique"),
    ).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Import 2 schemas" }));
    expect(mocks.importSchemaFile.mock.calls[0][0]).toMatchObject({ contentHash: null });
  });

  it("shows a refused selection with validator messages as SELECTION_INVALID inline and runs the review again (C4)", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    mocks.importSchemaFile.mockRejectedValueOnce(
      failure(400, [
        { propertyName: "Order", errorMessage: "Field 'x' references a missing schema." },
      ]),
    );

    await user.click(screen.getByRole("button", { name: "Import 3 schemas" }));

    const error = await screen.findByTestId("import-review-error");
    expect(error).toHaveTextContent("The selection can no longer be imported as it is.");
    expect(error).toHaveTextContent("Order: Field 'x' references a missing schema.");
    await waitFor(() => expect(mocks.previewSchemaImport).toHaveBeenCalledTimes(2));
  });

  it("shows an apply-time file error inline above the list without another review", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    mocks.importSchemaFile.mockRejectedValueOnce(failure(404));

    await user.click(screen.getByRole("button", { name: "Import 3 schemas" }));

    expect(await screen.findByTestId("import-review-error")).toHaveTextContent(
      "The uploaded file could not be found. Choose it again.",
    );
    expect(mocks.previewSchemaImport).toHaveBeenCalledTimes(1);
    expect(mocks.showErrorToast).not.toHaveBeenCalled();
  });

  it("catches a notification that arrives before the apply answer, and never shows raw reason codes (H7)", async () => {
    let settle: (value: unknown) => void = () => {};
    mocks.importSchemaFile.mockReturnValue(new Promise((resolve) => (settle = resolve)));
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    await user.click(screen.getByRole("button", { name: "Import 3 schemas" }));
    const { messageCoRelationId } = mocks.importSchemaFile.mock.calls[0][0];

    sendNotification({
      IsSuccess: true,
      CorrelationId: messageCoRelationId,
      Created: ["Customer"],
      Skipped: [{ SchemaName: "Tag", Reason: "somethingNew" }],
      FailedIndexes: [{ SchemaName: "Order", IndexName: "ix_1", Reason: "INDEX_CALL_FAILED" }],
    });
    await act(async () => settle({ isSuccess: true }));

    expect(
      within(await screen.findByTestId("import-result-created")).getByText("Customer"),
    ).toBeInTheDocument();
    expect(screen.getByTestId("import-result-skipped")).toHaveTextContent("Tag: Not imported");
    expect(screen.getByTestId("import-result-failed-indexes")).toHaveTextContent(
      "Order, index ix_1: The index could not be changed",
    );
    expect(screen.queryByText(/INDEX_CALL_FAILED|somethingNew/)).not.toBeInTheDocument();
  });

  it("goes Back to Choose file with the file kept", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    await user.click(screen.getByRole("button", { name: "Back" }));
    expect(screen.getByText("schema.json")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Review changes" })).toBeEnabled();
  });

  it("shows the generic toast when the upload fails", async () => {
    mocks.getPresignedUrl.mockResolvedValue({ isSuccess: false });
    const user = userEvent.setup();
    renderModal();
    await chooseFile(user);
    await user.click(screen.getByRole("button", { name: "Review changes" }));

    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({
        errors: "Something went wrong during upload",
      }),
    );
    expect(mocks.previewSchemaImport).not.toHaveBeenCalled();
  });

  it("leaves other apply errors to the existing toast", async () => {
    const user = userEvent.setup();
    renderModal();
    await openReview(user);
    const error = failure(500, [{ propertyName: "", errorMessage: "boom" }]);
    mocks.importSchemaFile.mockRejectedValueOnce(error);

    await user.click(screen.getByRole("button", { name: "Import 3 schemas" }));

    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({ errors: error.errors }),
    );
    expect(mocks.previewSchemaImport).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId("import-review-summary")).toBeInTheDocument();
  });
});
