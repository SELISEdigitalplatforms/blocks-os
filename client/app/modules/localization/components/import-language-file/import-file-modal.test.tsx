import type { ComponentProps } from "react";
import "@/modules/localization/i18n";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { delay, HttpResponse, http } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

import { Dialog } from "@/components/ui-kits/dialog/dialog";
import type {
  IImportFile,
  ILanguageImportReviewKey,
  ILanguageImportReviewKeysRequest,
} from "@/modules/localization/models/language";
import { createQueryWrapper } from "@/modules/localization/test-utils/query-wrapper";
import {
  analysingReview,
  dispatchImportNotification,
  exampleImportResult,
  exampleReview,
  exampleReviewKeysPage,
  failedReview,
  importNotification,
  reviewNotification,
  unchangedReview,
} from "@/modules/localization/test-utils/helpers/import-result";
import {
  importErrorBody,
  UILM_IMPORT_REVIEW_KEYS_PATTERN,
  UILM_IMPORT_REVIEW_PATTERN,
  uilmImportCancelReviewHandler,
  uilmImportHandler,
  uilmImportOpenReviewHandler,
  uilmImportPreviewHandler,
  uilmImportReviewHandler,
  uilmImportReviewKeysHandler,
} from "@/modules/localization/test-utils/msw/localization-handler";

const MB = 1024 * 1024;

const mocks = vi.hoisted(() => ({
  showErrorToast: vi.fn(),
  getPresignedUrl: vi.fn(),
  uploadFile: vi.fn(),
  completeUpload: vi.fn(),
  storageConfigurations: vi.fn(),
}));

vi.mock("@/hooks/use-toast", () => ({
  toast: vi.fn(),
  showErrorToast: (...args: unknown[]) => mocks.showErrorToast(...args),
  showSuccessToast: vi.fn(),
}));
vi.mock("@blocks-storage/hooks/use-storage-file", () => ({
  useGetPreSignedUrlForUpload: () => ({ mutateAsync: mocks.getPresignedUrl, isPending: false }),
  useUploadFile: () => ({ mutateAsync: mocks.uploadFile, isPending: false }),
  useCompleteUpload: () => ({ mutateAsync: mocks.completeUpload, isPending: false }),
}));
vi.mock("@blocks-storage/hooks/use-storage-configuration", () => ({
  useGetStorageConfigurations: () => mocks.storageConfigurations(),
}));

import {
  buildModuleBadgeColorMap,
  getModuleBadgeColorClass,
} from "@/modules/localization/utils/module-badge";
import ImportKeysDialog, { IMPORT_REVIEW_POLL_INTERVAL_MS } from "./import-file-modal";

// The import endpoints are served by MSW; the real service, hooks and HTTP client run.
const server = setupServer();
beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => server.resetHandlers());
afterAll(() => server.close());

type Calls = {
  preview: { fileId: string }[];
  status: { reviewId: string }[];
  open: unknown[];
  cancel: { reviewId: string }[];
  keys: ILanguageImportReviewKeysRequest[];
  apply: IImportFile[];
};

let calls: Calls;

const useDefaultHandlers = () =>
  server.use(
    uilmImportPreviewHandler(undefined, calls.preview),
    uilmImportReviewHandler(undefined, calls.status),
    uilmImportOpenReviewHandler(undefined, calls.open),
    uilmImportCancelReviewHandler(undefined, calls.cancel),
    uilmImportReviewKeysHandler(undefined, calls.keys),
    uilmImportHandler(undefined, calls.apply),
  );

beforeEach(() => {
  vi.clearAllMocks();
  calls = { preview: [], status: [], open: [], cancel: [], keys: [], apply: [] };
  // The Default storage configuration at Storage's ceiling: the import limit (49 MB) decides.
  mocks.storageConfigurations.mockReturnValue({
    data: [{ name: "Default", maxFileSizeInBytes: 100 * MB }],
    isError: false,
  });
  mocks.getPresignedUrl.mockResolvedValue({
    isSuccess: true,
    fileId: "file-1",
    uploadUrl: "https://storage.test/upload",
    uploadCompletionRequired: false,
  });
  mocks.uploadFile.mockResolvedValue(undefined);
  useDefaultHandlers();
});

/** Renders the dialog and waits until it has looked for an open review (#305 §4 Reopen). */
async function renderDialog(props: Partial<ComponentProps<typeof ImportKeysDialog>> = {}) {
  const onClose = vi.fn();
  const onImportStarted = vi.fn();
  const onImportRequestFailed = vi.fn();
  const onReviewStarted = vi.fn();
  const { wrapper: Wrapper } = createQueryWrapper();
  render(
    <Wrapper>
      <Dialog open onOpenChange={vi.fn()}>
        <ImportKeysDialog
          dialogTitle="Import Keys"
          projectKey="pk"
          onClose={onClose}
          onImportStarted={onImportStarted}
          onImportRequestFailed={onImportRequestFailed}
          onReviewStarted={onReviewStarted}
          {...props}
        />
      </Dialog>
    </Wrapper>,
  );
  await waitFor(() =>
    expect(screen.queryByTestId("import-loading-open-review")).not.toBeInTheDocument(),
  );
  return { onClose, onImportStarted, onImportRequestFailed, onReviewStarted };
}

const fileInput = () => document.querySelector('input[type="file"]') as HTMLInputElement;
const keysJson = () => new File(["[]"], "keys.json", { type: "application/json" });
const dialog = () => screen.getByTestId("import-keys-dialog");
const reviewButton = () => screen.getByRole("button", { name: "Review changes" });

async function chooseFile(user: ReturnType<typeof userEvent.setup>, file = keysJson()) {
  await user.upload(fileInput(), file);
  await waitFor(() => expect(reviewButton()).not.toBeDisabled());
}

/** The worker ends the analysis: the review's notification makes the dialog read its status. */
async function finishAnalysis(reviewId = "review-1", isSuccess = true) {
  await screen.findByTestId("import-analysing");
  act(() => dispatchImportNotification(reviewNotification(reviewId, isSuccess)));
}

async function openReview(user: ReturnType<typeof userEvent.setup>) {
  await chooseFile(user);
  await user.click(reviewButton());
  await finishAnalysis();
  await screen.findByTestId("import-review-summary");
  await screen.findAllByTestId("import-review-key");
}

const importButton = () => screen.getByTestId("import-keys-submit");
const steps = () => screen.getByRole("list", { name: "Import steps" });

describe("ImportKeysDialog — choose file", () => {
  it("opens on step 0 with the note, a single-file dropzone, the template control and a disabled Review (H1, H11)", async () => {
    await renderDialog();
    const steps = screen.getByRole("list", { name: "Import steps" });
    expect(within(steps).getByText("Choose file").closest("li")).toHaveAttribute(
      "aria-current",
      "step",
    );
    expect(screen.getByTestId("import-format-note")).toHaveTextContent("JSON format");
    expect(screen.getByText("JSON, CSV, XLSX · one file · max 49 MB")).toBeInTheDocument();
    expect(fileInput()).not.toHaveAttribute("multiple");
    // #416 H5: XLF is accepted too (it was hidden before).
    expect(fileInput().accept.split(",")).toEqual(
      expect.arrayContaining([".json", ".csv", ".xlsx", ".xlf"]),
    );
    expect(screen.getByRole("combobox", { name: "Template format" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Download template" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Cancel" })).toBeInTheDocument();
    expect(reviewButton()).toBeDisabled();
    expect(dialog()).toHaveClass("w-[min(96vw,760px)]", "max-w-none");
    expect(dialog()).not.toHaveClass("sm:max-w-[640px]");
  });

  it("refuses another file type, two files, or a file over 49 MB without uploading (C1)", async () => {
    await renderDialog();
    // #416 H5: an .xlf is accepted now, so a plain text file stands for the refused type.
    fireEvent.change(fileInput(), {
      target: {
        files: [new File(["keys"], "keys.txt", { type: "text/plain" })],
      },
    });
    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({
        errors: expect.stringMatching(/file type/i),
      }),
    );

    mocks.showErrorToast.mockClear();
    const big = keysJson();
    Object.defineProperty(big, "size", { value: 49 * MB + 1 });
    fireEvent.change(fileInput(), { target: { files: [big] } });
    // Over the import limit: said inline, as the file errors are (#305 §4 Step 1).
    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(
      "This file is larger than 49 MB.",
    );
    expect(screen.queryByText("keys.json")).not.toBeInTheDocument();

    mocks.showErrorToast.mockClear();
    fireEvent.change(fileInput(), {
      target: { files: [keysJson(), new File(["a"], "b.csv", { type: "text/csv" })] },
    });
    await waitFor(() => expect(mocks.showErrorToast).toHaveBeenCalled());

    expect(reviewButton()).toBeDisabled();
    expect(mocks.getPresignedUrl).not.toHaveBeenCalled();
  });

  it("accepts a file with an upper-case extension (SPEC13 C6)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user, new File(["[]"], "KEYS.JSON", { type: "application/json" }));
    expect(screen.getByText("KEYS.JSON")).toBeInTheDocument();
    expect(mocks.showErrorToast).not.toHaveBeenCalled();
  });

  it("shows the chosen file as a card in place of the drop area, and brings the drop area back on remove", async () => {
    const user = userEvent.setup();
    await renderDialog();
    const dropzone = await screen.findByTestId("import-dropzone");
    expect(dropzone).toHaveTextContent("Click to upload or drag and drop");
    expect(dropzone).toHaveTextContent("JSON");
    await chooseFile(user, new File(["x".repeat(2458)], "keys.json", { type: "application/json" }));

    const card = screen.getByTestId("import-chosen-file");
    expect(card).toHaveTextContent("keys.json");
    expect(screen.getByTestId("import-chosen-file-meta")).toHaveTextContent("JSON · 2.4 KB");
    expect(within(card).getByTestId("import-chosen-file-status")).toHaveTextContent(
      "Ready to review",
    );
    expect(screen.queryByTestId("import-dropzone")).not.toBeInTheDocument();

    await user.click(within(card).getByRole("button", { name: "Remove keys.json" }));
    expect(screen.queryByTestId("import-chosen-file")).not.toBeInTheDocument();
    expect(screen.getByTestId("import-dropzone")).toBeInTheDocument();
    expect(reviewButton()).toBeDisabled();
  });

  it("describes and downloads the template of the chosen format (H10)", async () => {
    const fetchMock = vi.fn().mockResolvedValue({ ok: true, blob: async () => new Blob(["x"]) });
    vi.stubGlobal("fetch", fetchMock);
    const createObjectURL = vi.fn(() => "blob:x");
    const revokeObjectURL = vi.fn();
    Object.assign(window.URL, { createObjectURL, revokeObjectURL });
    try {
      await renderDialog();
      fireEvent.click(screen.getByRole("combobox", { name: "Template format" }));
      fireEvent.click(screen.getByRole("option", { name: "CSV" }));
      expect(screen.getByTestId("import-format-note")).toHaveTextContent("CSV format");
      expect(screen.getByTestId("import-format-note")).toHaveTextContent("KeyName");
      fireEvent.click(screen.getByRole("button", { name: "Download template" }));
      await waitFor(() =>
        expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining("localization_csv.csv")),
      );
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it("shows a refused file's reason and problem lines inline and keeps the file (C2)", async () => {
    server.use(
      uilmImportPreviewHandler(() => ({
        status: 400,
        body: importErrorBody("MISSING_COLUMNS", "FileId", [{ row: 0, message: "KeyName" }]),
      })),
    );
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());

    const error = await screen.findByTestId("import-file-error");
    expect(error).toHaveAttribute("role", "alert");
    expect(error).toHaveTextContent("This file is missing required columns:");
    expect(within(error).getByRole("listitem")).toHaveTextContent("KeyName");
    expect(screen.getByText("keys.json")).toBeInTheDocument();
    expect(reviewButton()).not.toBeDisabled();
    expect(screen.queryByTestId("import-review-summary")).not.toBeInTheDocument();
  });

  it("explains TOO_MANY_KEYS and lists row problems as 'Row n' (C2)", async () => {
    server.use(
      uilmImportPreviewHandler(() => ({ status: 400, body: importErrorBody("TOO_MANY_KEYS") })),
    );
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(
      "This file has more than 50,000 keys. Split it and import each part.",
    );

    server.use(
      uilmImportPreviewHandler(() => ({
        status: 400,
        body: importErrorBody("INVALID_FILE", "FileId", [
          { row: 12, message: "Resources must be an array" },
        ]),
      })),
    );
    await user.click(reviewButton());
    await waitFor(() =>
      expect(screen.getByTestId("import-file-error")).toHaveTextContent(
        "Row 12: Resources must be an array",
      ),
    );
  });

  it("shows a toast and stays on step 0 when the upload or the preview fails otherwise (C3)", async () => {
    mocks.getPresignedUrl.mockResolvedValueOnce({ isSuccess: false, errors: "Storage is down" });
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({ errors: "Storage is down" }),
    );
    expect(reviewButton()).not.toBeDisabled();

    server.use(
      uilmImportPreviewHandler(() => ({
        status: 502,
        body: importErrorBody("FILE_DOWNLOAD_FAILED"),
      })),
    );
    await user.click(reviewButton());
    await waitFor(() => expect(mocks.showErrorToast).toHaveBeenCalledTimes(2));
    expect(screen.queryByTestId("import-file-error")).not.toBeInTheDocument();
    expect(screen.getByText("keys.json")).toBeInTheDocument();
    expect(reviewButton()).not.toBeDisabled();
  });

  it("sends one upload for a double-clicked Review changes (C7)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user);
    const button = reviewButton();
    fireEvent.click(button);
    fireEvent.click(button);
    await screen.findByTestId("import-analysing");
    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
    expect(calls.preview).toHaveLength(1);
  });

  it("never imports when cancelled on step 0 or step 1 (C11)", async () => {
    const user = userEvent.setup();
    const { onClose, onImportStarted } = await renderDialog();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onClose).toHaveBeenCalledTimes(1);

    await openReview(user);
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onClose).toHaveBeenCalledTimes(2);
    expect(calls.apply).toHaveLength(0);
    expect(onImportStarted).not.toHaveBeenCalled();
  });
});

describe("ImportKeysDialog — review", () => {
  it("uploads, reviews, focuses the step heading and shows the review (H2, H3, H4, H11)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);

    expect(mocks.getPresignedUrl).toHaveBeenCalledWith(
      expect.objectContaining({ name: "keys.json", projectKey: "pk", accessModifier: "Private" }),
    );
    expect(mocks.uploadFile).toHaveBeenCalledTimes(1);
    expect(calls.preview).toEqual([{ fileId: "file-1" }]);
    await waitFor(() => expect(screen.getByTestId("import-step-heading")).toHaveFocus());
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Review changes");
    expect(dialog()).toHaveClass("w-[min(96vw,760px)]", "max-w-none");

    expect(screen.getByTestId("import-review-summary")).toHaveTextContent(
      "3 keys: 1 new, 1 changed, 1 blocked",
    );
    expect(screen.getByTestId("import-review-warning")).toHaveTextContent(
      "1 language not in this project will be skipped: it-IT",
    );
    const modules = screen.getAllByTestId("import-review-module");
    expect(modules[0]).toHaveTextContent("app");
    expect(within(modules[0]).getByTestId("import-status-chip")).toHaveTextContent("New");
    expect(modules[1]).toHaveTextContent("web");

    // Changed first (D2): page 1 of 50.
    expect(calls.keys[0]).toEqual({
      reviewId: "review-1",
      page: 1,
      pageSize: 50,
      status: "changed",
      moduleName: null,
      search: null,
    });
    const rows = screen.getAllByTestId("import-review-key");
    expect(rows).toHaveLength(1);
    expect(rows[0]).toHaveTextContent("web · btn.save");
    expect(within(rows[0]).getByTestId("import-status-chip")).toHaveTextContent("Changed");
    expect(rows[0]).toHaveTextContent("de-DE");
    expect(rows[0]).toHaveTextContent("Speichern");
    expect(rows[0]).toHaveTextContent("Sichern");
    expect(importButton()).toHaveTextContent("Import 2 keys");
    expect(importButton()).not.toBeDisabled();
  });

  it("requests the list again on filter, search and page changes, resetting to page 1 (H5, H12)", async () => {
    const many: ILanguageImportReviewKey[] = Array.from({ length: 120 }, (_, i) => ({
      rowIndex: i + 1,
      moduleName: i % 2 ? "web" : "app",
      keyName: `key.${i + 1}`,
      status: "new",
      reasonCode: null,
      changes: [{ culture: "en-US", current: null, incoming: `v${i}` }],
    }));
    server.use(
      uilmImportReviewHandler(
        () => ({
          body: exampleReview({
            summary: {
              totalKeys: 120,
              newKeys: 120,
              changedKeys: 0,
              unchangedKeys: 0,
              blockedKeys: 0,
              newModules: 0,
            },
          }),
        }),
        calls.status,
      ),
      uilmImportReviewKeysHandler(
        (body) => ({ body: exampleReviewKeysPage(body, many) }),
        calls.keys,
      ),
    );
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);
    expect(calls.keys.at(-1)).toMatchObject({ status: "new", page: 1 });
    expect(screen.getAllByTestId("import-review-key")).toHaveLength(50);
    expect(screen.getByTestId("import-review-total")).toHaveTextContent("120 keys match.");
    expect(screen.getByText("Page 1 of 3")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /next/i }));
    await waitFor(() => expect(calls.keys.at(-1)).toMatchObject({ page: 2 }));
    await screen.findByText("Page 2 of 3");

    // Rows per page, as under the other localization tables; a new size goes back to page 1.
    const pagination = screen.getByTestId("import-review-pagination");
    expect(within(pagination).getByText("Rows per page")).toBeInTheDocument();
    fireEvent.click(within(pagination).getByRole("combobox"));
    fireEvent.click(screen.getByRole("option", { name: "20" }));
    await waitFor(() => expect(calls.keys.at(-1)).toMatchObject({ pageSize: 20, page: 1 }));
    await screen.findByText("Page 1 of 6");

    fireEvent.click(screen.getByRole("combobox", { name: "Module" }));
    fireEvent.click(screen.getByRole("option", { name: "web" }));
    await waitFor(() => expect(calls.keys.at(-1)).toMatchObject({ moduleName: "web", page: 1 }));

    fireEvent.click(screen.getByRole("combobox", { name: "Status" }));
    fireEvent.click(screen.getByRole("option", { name: "All" }));
    await waitFor(() => expect(calls.keys.at(-1)).toMatchObject({ status: null, page: 1 }));

    await user.type(screen.getByRole("textbox", { name: "Search keys" }), "  key.1 ");
    await waitFor(() => expect(calls.keys.at(-1)).toMatchObject({ search: "key.1", page: 1 }));
    // One request for the debounced search, not one per keystroke.
    expect(calls.keys.filter((c) => c.search && c.search !== "key.1")).toHaveLength(0);
  });

  it("keeps the previous rows busy while the next page loads", async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => (release = resolve));
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);
    server.use(
      http.post(UILM_IMPORT_REVIEW_KEYS_PATTERN, async ({ request }) => {
        const body = (await request.json()) as ILanguageImportReviewKeysRequest;
        await gate;
        return HttpResponse.json(exampleReviewKeysPage(body));
      }),
    );
    fireEvent.click(screen.getByRole("combobox", { name: "Status" }));
    fireEvent.click(screen.getByRole("option", { name: "All" }));
    await waitFor(() =>
      expect(screen.getByTestId("import-review-keys")).toHaveAttribute("aria-busy", "true"),
    );
    expect(screen.getAllByTestId("import-review-key")[0]).toHaveTextContent("web · btn.save");
    release();
    await waitFor(() => expect(screen.getAllByTestId("import-review-key")).toHaveLength(3));
    expect(screen.getByTestId("import-review-keys")).toHaveAttribute("aria-busy", "false");
    expect(screen.getByText("Skipped: the row has no key name.")).toBeInTheDocument();
  });

  it("discards an answer for an older filter (C10)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);
    server.use(
      http.post(UILM_IMPORT_REVIEW_KEYS_PATTERN, async ({ request }) => {
        const body = (await request.json()) as ILanguageImportReviewKeysRequest;
        // The "new" answer comes back last.
        if (body.status === "new") await delay(150);
        return HttpResponse.json(exampleReviewKeysPage(body));
      }),
    );
    fireEvent.click(screen.getByRole("combobox", { name: "Status" }));
    fireEvent.click(screen.getByRole("option", { name: "New" }));
    fireEvent.click(screen.getByRole("combobox", { name: "Status" }));
    fireEvent.click(screen.getByRole("option", { name: "Blocked" }));
    await waitFor(() =>
      expect(screen.getByTestId("import-review-keys")).toHaveAttribute("aria-busy", "false"),
    );
    await act(() => delay(200));
    const rows = screen.getAllByTestId("import-review-key");
    expect(rows).toHaveLength(1);
    expect(within(rows[0]).getByTestId("import-status-chip")).toHaveTextContent("Blocked");
  });

  it("does not send a search over 200 characters and shows a hint (C12)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);
    fireEvent.change(screen.getByRole("textbox", { name: "Search keys" }), {
      target: { value: "x".repeat(201) },
    });
    expect(screen.getByTestId("import-search-too-long")).toHaveTextContent(
      "Search is limited to 200 characters.",
    );
    await act(() => delay(400));
    expect(calls.keys.some((c) => (c.search ?? "").length > 200)).toBe(false);
  });

  it("shows modules in their language-table colours and key names like the table", async () => {
    const user = userEvent.setup();
    const languageModules = [
      {
        moduleName: "web",
        name: null,
        itemId: "m1",
        createDate: "2026-01-01T00:00:00Z",
        lastUpdateDate: "2026-01-01T00:00:00Z",
        createdBy: null,
        lastUpdatedBy: null,
        tenantId: "pk",
      },
    ];
    await renderDialog({ languageModules });
    await openReview(user);

    const webColor = getModuleBadgeColorClass("m1", buildModuleBadgeColorMap(languageModules));
    const [appRow, webRow] = screen.getAllByTestId("import-review-module");
    // A module the file would create has no colour yet: an outlined pill.
    expect(within(appRow).getByTestId("import-review-module-badge")).toHaveClass("border-dashed");
    expect(within(webRow).getByTestId("import-review-module-badge")).toHaveClass(
      ...webColor.split(" "),
    );

    const [firstKey] = screen.getAllByTestId("import-review-key");
    expect(within(firstKey).getByTestId("import-review-module-badge")).toHaveClass(
      ...webColor.split(" "),
    );
    expect(within(firstKey).getByTestId("import-review-key-name")).toHaveClass("text-primary");
    expect(screen.getByTestId("import-review-file-name")).toHaveTextContent("keys.json");
  });

  it("colours non-zero module counts by status and fades zeros (SPEC30 H6)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);

    // web: 0 new, 1 changed, 0 unchanged, 1 blocked.
    const [, web] = screen.getAllByTestId("import-review-module");
    const [, newCell, changedCell, unchangedCell, blockedCell] = within(web).getAllByRole("cell");
    expect(newCell).toHaveTextContent("0");
    expect(newCell).toHaveClass("text-low-emphasis");
    expect(changedCell).toHaveClass("font-semibold", "text-warning-700");
    expect(unchangedCell).toHaveClass("text-low-emphasis");
    expect(blockedCell).toHaveClass("font-semibold", "text-red-700");
    const [app] = screen.getAllByTestId("import-review-module");
    expect(within(app).getAllByRole("cell")[1]).toHaveClass("font-semibold", "text-blue-700");
  });

  it("colours modules before the module list loads, then switches to the list's colours (SPEC30 C2)", async () => {
    const user = userEvent.setup();
    const languageModules = [
      {
        moduleName: "other",
        name: null,
        itemId: "m0",
        createDate: "2025-01-01T00:00:00Z",
        lastUpdateDate: "2025-01-01T00:00:00Z",
        createdBy: null,
        lastUpdatedBy: null,
        tenantId: "pk",
      },
      {
        moduleName: "web",
        name: null,
        itemId: "m1",
        createDate: "2026-01-01T00:00:00Z",
        lastUpdateDate: "2026-01-01T00:00:00Z",
        createdBy: null,
        lastUpdatedBy: null,
        tenantId: "pk",
      },
    ];
    const { wrapper: Wrapper } = createQueryWrapper();
    const tree = (modules?: typeof languageModules) => (
      <Wrapper>
        <Dialog open onOpenChange={vi.fn()}>
          <ImportKeysDialog dialogTitle="Import Keys" projectKey="pk" languageModules={modules} />
        </Dialog>
      </Wrapper>
    );
    const { rerender } = render(tree(undefined));
    await waitFor(() =>
      expect(screen.queryByTestId("import-loading-open-review")).not.toBeInTheDocument(),
    );
    await openReview(user);

    const webBadge = () =>
      within(screen.getAllByTestId("import-review-module")[1]).getByTestId(
        "import-review-module-badge",
      );
    // Not loaded yet: a palette colour by id, never the new-module outline.
    expect(webBadge()).toHaveClass(...getModuleBadgeColorClass("m1").split(" "));
    expect(webBadge()).not.toHaveClass("border-dashed");

    rerender(tree(languageModules));
    // Loaded: the Translations list's colour (web is the second-oldest module, palette entry 1).
    const listColour = getModuleBadgeColorClass("m1", buildModuleBadgeColorMap(languageModules));
    expect(webBadge()).toHaveClass(...listColour.split(" "));
  });

  it("truncates a long module name with a title and wraps a long key (SPEC30 C7)", async () => {
    const user = userEvent.setup();
    const longModule = "m".repeat(200);
    const longKey = "k".repeat(200);
    server.use(
      uilmImportReviewHandler(
        (body) => ({
          body: exampleReview({
            reviewId: body.reviewId,
            modules: [
              {
                moduleName: longModule,
                moduleId: "m9",
                isNew: false,
                newKeys: 1,
                changedKeys: 0,
                unchangedKeys: 0,
                blockedKeys: 0,
              },
            ],
          }),
        }),
        calls.status,
      ),
      uilmImportReviewKeysHandler(
        (body) => ({
          body: exampleReviewKeysPage({ ...body, status: null }, [
            {
              rowIndex: 1,
              moduleName: longModule,
              keyName: longKey,
              status: "new",
              reasonCode: null,
              changes: [{ culture: "en-US", current: null, incoming: "Home" }],
            },
          ]),
        }),
        calls.keys,
      ),
    );
    await renderDialog();
    await openReview(user);

    const moduleBadge = within(screen.getByTestId("import-review-modules")).getByTestId(
      "import-review-module-badge",
    );
    expect(moduleBadge).toHaveAttribute("title", longModule);
    expect(moduleBadge).toHaveClass("truncate", "max-w-full");
    const keyName = await screen.findByTestId("import-review-key-name");
    expect(keyName).toHaveTextContent(longKey);
    expect(keyName).toHaveClass("break-all", "min-w-0");
    expect(dialog()).toHaveClass("w-[min(96vw,760px)]");
  });

  it("keeps field focus rings flush, keyboard-only and unclipped", async () => {
    const user = userEvent.setup();
    await renderDialog();
    const template = screen.getByRole("combobox", { name: "Template format" });
    await openReview(user);

    const fields = [
      screen.getByRole("combobox", { name: "Status" }),
      screen.getByRole("combobox", { name: "Module" }),
      screen.getByRole("textbox", { name: "Search keys" }),
    ];
    for (const field of fields) {
      expect(field).toHaveClass("focus-visible:ring-2", "focus-visible:ring-offset-0");
      expect(field).not.toHaveClass("focus:ring-2", "focus:ring-offset-2");
      expect(field).not.toHaveClass("focus-visible:ring-offset-2");
    }
    expect(template).toHaveClass("focus:ring-0", "focus-visible:ring-2");
    expect(template).not.toHaveClass("focus:ring-2");
    // Inset so a ring at the scroll box's edge is not clipped.
    expect(screen.getByTestId("import-review-step")).toHaveClass("-m-1", "p-1", "overflow-y-auto");
  });

  it("goes Back with the file kept and reviews again without uploading again (H6)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);
    await user.click(screen.getByRole("button", { name: "Back" }));
    await waitFor(() => expect(screen.getByTestId("import-step-heading")).toHaveFocus());
    expect(screen.getByText("keys.json")).toBeInTheDocument();
    await user.click(reviewButton());
    await finishAnalysis();
    await screen.findByTestId("import-review-summary");
    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
    expect(calls.preview).toHaveLength(2);
  });

  it("disables the import of a review with nothing to import (C6)", async () => {
    server.use(
      uilmImportReviewHandler((body) => ({
        body: { ...unchangedReview(), reviewId: body.reviewId },
      })),
    );
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
    await finishAnalysis();
    expect(await screen.findByTestId("import-nothing-to-import")).toHaveTextContent(
      "Nothing to import: every key is unchanged or blocked.",
    );
    expect(importButton()).toBeDisabled();
    expect(importButton()).toHaveTextContent("Nothing to import");
    await waitFor(() => expect(calls.keys.at(-1)).toMatchObject({ status: null }));
  });

  it("re-runs the review when a page says it expired (C5)", async () => {
    let expired = true;
    server.use(
      uilmImportReviewKeysHandler((body) =>
        expired && body.reviewId === "review-1"
          ? { status: 404, body: importErrorBody("REVIEW_NOT_FOUND", "ReviewId") }
          : { body: exampleReviewKeysPage(body) },
      ),
      uilmImportPreviewHandler(() => {
        const first = calls.preview.length === 1;
        if (!first) expired = false;
        return { body: analysingReview({ reviewId: first ? "review-1" : "review-2" }) };
      }, calls.preview),
    );
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
    await finishAnalysis("review-1");
    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({
        errors: "The review expired. It has been run again.",
      }),
    );
    await waitFor(() => expect(calls.preview).toHaveLength(2));
    // Run again: analysed again (#305 §6.9).
    await finishAnalysis("review-2");
    await screen.findAllByTestId("import-review-key");
    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
  });

  it("shows the length-only hint only under a change whose values are equal (#304 H5)", async () => {
    const rows: ILanguageImportReviewKey[] = [
      {
        rowIndex: 1,
        moduleName: "web",
        keyName: "btn.save",
        status: "changed",
        reasonCode: null,
        changes: [{ culture: "en-US", current: "Save", incoming: "Save" }],
      },
      {
        rowIndex: 2,
        moduleName: "web",
        keyName: "btn.cancel",
        status: "changed",
        reasonCode: null,
        changes: [{ culture: "en-US", current: "Cancel", incoming: "Close" }],
      },
    ];
    server.use(
      uilmImportReviewKeysHandler(
        (body) => ({ body: exampleReviewKeysPage(body, rows) }),
        calls.keys,
      ),
    );
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);

    const [lengthOnly, valueChange] = screen.getAllByTestId("import-review-key");
    expect(within(lengthOnly).getByText("Only the character length changes.")).toBeInTheDocument();
    expect(within(valueChange).queryByText("Only the character length changes.")).toBeNull();
  });
});

describe("ImportKeysDialog — import and result", () => {
  it("imports with the review fields, then shows the correlated result (H7, H8, C9)", async () => {
    const user = userEvent.setup();
    const { onImportStarted, onImportRequestFailed } = await renderDialog();
    await openReview(user);
    await user.click(importButton());

    await screen.findByTestId("import-started");
    expect(calls.apply).toHaveLength(1);
    const sent = calls.apply[0];
    expect(sent).toEqual({
      messageCoRelationId: expect.any(String),
      fileId: "file-1",
      projectKey: "pk",
      reviewId: "review-1",
      contentHash: "hash-1",
      reviewFingerprint: "fingerprint-1",
    });
    expect(onImportStarted).toHaveBeenCalledWith({
      correlationId: sent.messageCoRelationId,
      fileName: "keys.json",
    });
    expect(onImportRequestFailed).not.toHaveBeenCalled();
    await waitFor(() => expect(screen.getByTestId("import-step-heading")).toHaveFocus());
    expect(screen.getByTestId("import-started")).toHaveTextContent(
      "Import started. You can close this dialog; progress also shows on the page.",
    );
    expect(dialog()).toHaveClass("w-[min(96vw,760px)]", "max-w-none");
    expect(dialog()).not.toHaveClass("sm:max-w-[640px]");

    // Another import's notification is ignored (C9).
    act(() => dispatchImportNotification(importNotification("someone-else", false)));
    expect(screen.getByTestId("import-started")).toBeInTheDocument();

    act(() => dispatchImportNotification(importNotification(sent.messageCoRelationId, true)));
    const result = await screen.findByTestId("import-result");
    expect(within(result).getByTestId("import-result-created")).toHaveTextContent("Created1");
    expect(within(result).getByTestId("import-result-updated")).toHaveTextContent("Updated1");
    expect(within(result).getByTestId("import-result-unchanged")).toHaveTextContent("Unchanged0");
    expect(within(result).getByTestId("import-result-skipped")).toHaveTextContent("Skipped1");
    expect(within(result).getByTestId("import-result-new-modules")).toHaveTextContent(
      "New modules1",
    );
    expect(within(result).getByTestId("import-result-skipped-languages")).toHaveTextContent(
      "it-IT",
    );
    // The footer Close beside the dialog's own close icon.
    expect(screen.getAllByRole("button", { name: "Close" })).toHaveLength(2);
  });

  it("shows the mapped reason of a failed import (C8)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);
    await user.click(importButton());
    await screen.findByTestId("import-started");
    act(() =>
      dispatchImportNotification(
        importNotification(
          calls.apply[0].messageCoRelationId,
          false,
          exampleImportResult({ errorCode: "PARTIALLY_APPLIED" }),
        ),
      ),
    );
    const failure = await screen.findByTestId("import-failed-reason");
    expect(failure).toHaveAttribute("role", "alert");
    expect(failure).toHaveTextContent("Import failed");
    expect(failure).toHaveTextContent("import the same file again to complete it");
  });

  it("re-reviews after a 409 and stays on step 1 with the new counts (C4, C15)", async () => {
    server.use(
      uilmImportHandler(
        () => ({ status: 409, body: importErrorBody("KEYS_CHANGED_AFTER_REVIEW", "ReviewId") }),
        calls.apply,
      ),
      uilmImportPreviewHandler(
        () => ({
          body: analysingReview({ reviewId: calls.preview.length === 1 ? "review-1" : "review-2" }),
        }),
        calls.preview,
      ),
      uilmImportReviewHandler(
        (body) =>
          body.reviewId === "review-1"
            ? { body: exampleReview() }
            : {
                body: exampleReview({
                  reviewId: "review-2",
                  summary: {
                    totalKeys: 3,
                    newKeys: 0,
                    changedKeys: 2,
                    unchangedKeys: 0,
                    blockedKeys: 1,
                    newModules: 0,
                  },
                }),
              },
        calls.status,
      ),
    );
    const user = userEvent.setup();
    const { onImportRequestFailed } = await renderDialog();
    await openReview(user);
    await user.click(importButton());

    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({
        errors: "Keys or the file changed after your review. The review has been updated.",
      }),
    );
    expect(onImportRequestFailed).toHaveBeenCalledWith(calls.apply[0].messageCoRelationId);
    // The new review is analysed first (#305 §6.9).
    await finishAnalysis("review-2");
    await waitFor(() =>
      expect(screen.getByTestId("import-review-summary")).toHaveTextContent(
        "3 keys: 2 changed, 1 blocked",
      ),
    );
    expect(calls.preview).toEqual([{ fileId: "file-1" }, { fileId: "file-1" }]);
    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
    expect(importButton()).toHaveTextContent("Import 2 keys");
    expect(screen.queryByTestId("import-started")).not.toBeInTheDocument();
  });

  it("sends one import for a double click, and treats REVIEW_ALREADY_APPLIED as started (C7)", async () => {
    server.use(
      uilmImportHandler(
        () =>
          calls.apply.length === 1
            ? { status: 504, body: { isSuccess: false, errors: { general: "timeout" } } }
            : { status: 409, body: importErrorBody("REVIEW_ALREADY_APPLIED", "ReviewId") },
        calls.apply,
      ),
    );
    const user = userEvent.setup();
    const { onImportStarted } = await renderDialog();
    await openReview(user);
    fireEvent.click(importButton());
    fireEvent.click(importButton());
    await waitFor(() => expect(mocks.showErrorToast).toHaveBeenCalled());
    expect(calls.apply).toHaveLength(1);

    // The retry is refused because the first request was queued after all: wait for that import.
    await user.click(importButton());
    await screen.findByTestId("import-started");
    expect(calls.apply).toHaveLength(2);
    const first = calls.apply[0].messageCoRelationId;
    expect(onImportStarted).toHaveBeenLastCalledWith({
      correlationId: first,
      fileName: "keys.json",
    });
    act(() => dispatchImportNotification(importNotification(first, true)));
    expect(await screen.findByTestId("import-result")).toBeInTheDocument();
  });

  it("tells the page an import that failed to start is gone (C15) and shows other apply errors inline", async () => {
    server.use(
      uilmImportHandler(
        () => ({ status: 400, body: importErrorBody("REVIEW_MISMATCH", "ReviewFingerprint") }),
        calls.apply,
      ),
    );
    const user = userEvent.setup();
    const { onImportStarted, onImportRequestFailed } = await renderDialog();
    await openReview(user);
    await user.click(importButton());
    const error = await screen.findByTestId("import-review-error");
    expect(error).toHaveTextContent("The review does not match this import");
    const id = calls.apply[0].messageCoRelationId;
    expect(onImportStarted).toHaveBeenCalledWith({ correlationId: id, fileName: "keys.json" });
    expect(onImportRequestFailed).toHaveBeenCalledWith(id);
    expect(onImportStarted.mock.invocationCallOrder[0]).toBeLessThan(
      onImportRequestFailed.mock.invocationCallOrder[0],
    );
    expect(importButton()).not.toBeDisabled();
  });
});

describe("ImportKeysDialog — background review (#305)", () => {
  /** Captures the dialog's 3 s status timer instead of scheduling it; other timers run as usual. */
  const capturePolling = () => {
    const realSetInterval = window.setInterval.bind(window);
    const polls: { tick: () => void; id: number }[] = [];
    let nextId = 900_000;
    const setIntervalSpy = vi.spyOn(window, "setInterval").mockImplementation(((
      handler: TimerHandler,
      timeout?: number,
      ...rest: unknown[]
    ) => {
      if (timeout !== IMPORT_REVIEW_POLL_INTERVAL_MS) {
        return realSetInterval(handler, timeout, ...rest);
      }
      nextId += 1;
      polls.push({ tick: handler as () => void, id: nextId });
      return nextId;
    }) as typeof window.setInterval);
    const clearIntervalSpy = vi.spyOn(window, "clearInterval");
    return {
      polls,
      cleared: (id: number) => clearIntervalSpy.mock.calls.some(([cleared]) => cleared === id),
      restore: () => {
        setIntervalSpy.mockRestore();
        clearIntervalSpy.mockRestore();
      },
    };
  };

  async function startReview(user: ReturnType<typeof userEvent.setup>) {
    await chooseFile(user);
    await user.click(reviewButton());
    return screen.findByTestId("import-analysing");
  }

  it("shows the analysing state with the file name and Cancel, Import disabled and no Back (H3, C17)", async () => {
    const user = userEvent.setup();
    const { onReviewStarted } = await renderDialog();
    const analysing = await startReview(user);

    expect(calls.preview).toEqual([{ fileId: "file-1" }]);
    expect(onReviewStarted).toHaveBeenCalledWith("review-1", "keys.json");
    expect(analysing).toBe(screen.getByRole("status"));
    expect(analysing).toHaveAttribute("aria-live", "polite");
    expect(analysing).toHaveTextContent("Analysing file…");
    expect(analysing).toHaveTextContent(
      "You can close this dialog. You will be notified when the file is ready to review.",
    );
    expect(screen.getByTestId("import-analysing-file")).toHaveTextContent("keys.json");
    expect(screen.getByTestId("import-analysing-file").className).toContain("font-mono");
    expect(screen.getByTestId("import-analysing-file").className).toContain("break-all");
    expect(within(steps()).getByText("Review changes").closest("li")).toHaveAttribute(
      "aria-current",
      "step",
    );
    expect(importButton()).toBeDisabled();
    expect(importButton()).toHaveTextContent("Import");
    expect(screen.getByTestId("import-cancel-analysis")).toHaveTextContent("Cancel");
    expect(screen.queryByRole("button", { name: "Back" })).not.toBeInTheDocument();
    // Nothing is read before the first 3 s tick, and no key page while analysing.
    expect(calls.status).toHaveLength(0);
    expect(calls.keys).toHaveLength(0);
  });

  it("reads the status every 3 s while analysing and stops when ready (H3)", async () => {
    let answers = 0;
    server.use(
      uilmImportReviewHandler((body) => {
        answers += 1;
        return {
          body: answers < 3 ? analysingReview({ reviewId: body.reviewId }) : exampleReview(),
        };
      }, calls.status),
    );
    const polling = capturePolling();
    try {
      const user = userEvent.setup();
      await renderDialog();
      await startReview(user);
      expect(polling.polls).toHaveLength(1);
      const { tick, id } = polling.polls[0];

      act(() => tick());
      await waitFor(() => expect(calls.status).toEqual([{ reviewId: "review-1" }]));
      expect(screen.getByTestId("import-analysing")).toBeInTheDocument();

      act(() => tick());
      await waitFor(() => expect(calls.status).toHaveLength(2));
      expect(screen.getByTestId("import-analysing")).toBeInTheDocument();

      act(() => tick());
      await screen.findByTestId("import-review-summary");
      expect(calls.status).toHaveLength(3);
      await screen.findAllByTestId("import-review-key");
      expect(polling.cleared(id)).toBe(true);
      expect(importButton()).toHaveTextContent("Import 2 keys");
    } finally {
      polling.restore();
    }
  });

  it("reads the status at once on this review's notification and ignores other notifications (H3, C14)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await startReview(user);

    act(() => dispatchImportNotification(reviewNotification("another-review", true)));
    act(() => dispatchImportNotification(importNotification("some-import", true)));
    await act(() => delay(50));
    expect(calls.status).toHaveLength(0);
    expect(screen.getByTestId("import-analysing")).toBeInTheDocument();

    act(() => dispatchImportNotification(reviewNotification("review-1", true)));
    await screen.findByTestId("import-review-summary");
    expect(calls.status).toEqual([{ reviewId: "review-1" }]);
  });

  it.each([
    [
      "MISSING_COLUMNS",
      [{ row: 0, message: "KeyName" }],
      "This file is missing required columns:",
      ["KeyName"],
    ],
    [
      "TOO_MANY_KEYS",
      [],
      "This file has more than 50,000 keys. Split it and import each part.",
      [],
    ],
    ["FILE_TOO_LARGE", [], "This file is larger than 49 MB.", []],
    [
      "INVALID_FILE",
      [{ row: 4, message: "Resources must be an array" }],
      "This file could not be read:",
      ["Row 4: Resources must be an array"],
    ],
    ["EMPTY_FILE", [], "This file has no keys.", []],
    ["FILE_NOT_FOUND", [], "The uploaded file was not found. Choose it again.", []],
    ["FILE_DOWNLOAD_FAILED", [], "The file could not be read from Storage. Try again.", []],
    ["IMPORT_FAILED", [], "The import failed. Try again.", []],
    ["ANALYSIS_TIMED_OUT", [], "Analysing the file took too long. Try again.", []],
  ])(
    "a failed analysis (%s) goes back to the file step with its reason, and Review retries without uploading (C2–C4)",
    async (code, problems, message, details) => {
      server.use(
        uilmImportReviewHandler(
          (body) => ({ body: failedReview(code, problems, { reviewId: body.reviewId }) }),
          calls.status,
        ),
      );
      const user = userEvent.setup();
      await renderDialog();
      await startReview(user);
      act(() => dispatchImportNotification(reviewNotification("review-1", false, code)));

      const error = await screen.findByTestId("import-file-error");
      expect(error).toHaveAttribute("role", "alert");
      expect(within(error).getByText(message)).toBeInTheDocument();
      expect(
        within(error)
          .queryAllByRole("listitem")
          .map((item) => item.textContent),
      ).toEqual(details);
      expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Choose file");
      expect(screen.getByText("keys.json")).toBeInTheDocument();
      expect(reviewButton()).not.toBeDisabled();

      server.use(uilmImportReviewHandler(undefined, calls.status));
      await user.click(reviewButton());
      await screen.findByTestId("import-analysing");
      expect(calls.preview).toEqual([{ fileId: "file-1" }, { fileId: "file-1" }]);
      expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
      expect(mocks.uploadFile).toHaveBeenCalledTimes(1);
    },
  );

  it("cancels the analysis, keeps the file, stops reading the status and reviews again without uploading (H5)", async () => {
    const polling = capturePolling();
    try {
      const user = userEvent.setup();
      await renderDialog();
      await startReview(user);
      const { id } = polling.polls[0];

      await user.click(screen.getByTestId("import-cancel-analysis"));
      await waitFor(() => expect(calls.cancel).toEqual([{ reviewId: "review-1" }]));
      expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Choose file");
      expect(screen.getByText("keys.json")).toBeInTheDocument();
      expect(screen.queryByTestId("import-file-error")).not.toBeInTheDocument();
      expect(polling.cleared(id)).toBe(true);

      // A late notification for the cancelled review changes nothing.
      act(() => dispatchImportNotification(reviewNotification("review-1", true)));
      await act(() => delay(50));
      expect(calls.status).toHaveLength(0);

      await user.click(reviewButton());
      await screen.findByTestId("import-analysing");
      expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
      expect(calls.preview).toHaveLength(2);
    } finally {
      polling.restore();
    }
  });

  it("drops a status answer that comes back after Cancel (stale answers)", async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => (release = resolve));
    server.use(
      http.post(UILM_IMPORT_REVIEW_PATTERN, async ({ request }) => {
        calls.status.push((await request.json()) as { reviewId: string });
        await gate;
        return HttpResponse.json(exampleReview());
      }),
    );
    const user = userEvent.setup();
    await renderDialog();
    await startReview(user);
    act(() => dispatchImportNotification(reviewNotification("review-1", true)));
    await waitFor(() => expect(calls.status).toHaveLength(1));

    await user.click(screen.getByTestId("import-cancel-analysis"));
    release();
    await act(() => delay(50));
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Choose file");
    expect(screen.queryByTestId("import-review-summary")).not.toBeInTheDocument();
  });

  it("reads the status again when the notification comes while a read is in flight", async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => (release = resolve));
    let answers = 0;
    server.use(
      http.post(UILM_IMPORT_REVIEW_PATTERN, async ({ request }) => {
        calls.status.push((await request.json()) as { reviewId: string });
        answers += 1;
        if (answers === 1) {
          await gate;
          return HttpResponse.json(analysingReview());
        }
        return HttpResponse.json(exampleReview());
      }),
    );
    const user = userEvent.setup();
    await renderDialog();
    await startReview(user);
    act(() => dispatchImportNotification(reviewNotification("review-1", true)));
    await waitFor(() => expect(calls.status).toHaveLength(1));
    act(() => dispatchImportNotification(reviewNotification("review-1", true)));
    release();
    await screen.findByTestId("import-review-summary");
    expect(calls.status).toHaveLength(2);
  });

  it("goes back to the file step when the review is gone, and keeps waiting on other failures", async () => {
    server.use(
      uilmImportReviewHandler(() => ({ status: 500, body: { isSuccess: false } }), calls.status),
    );
    const user = userEvent.setup();
    await renderDialog();
    await startReview(user);
    act(() => dispatchImportNotification(reviewNotification("review-1", true)));
    await waitFor(() => expect(calls.status).toHaveLength(1));
    await act(() => delay(50));
    expect(screen.getByTestId("import-analysing")).toBeInTheDocument();

    server.use(
      uilmImportReviewHandler(
        () => ({ status: 404, body: importErrorBody("REVIEW_NOT_FOUND", "ReviewId") }),
        calls.status,
      ),
    );
    act(() => dispatchImportNotification(reviewNotification("review-1", true)));
    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({ errors: "The review expired." }),
    );
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Choose file");
    expect(screen.getByText("keys.json")).toBeInTheDocument();
  });

  it("says when Cancel fails, but not when the review is already gone", async () => {
    server.use(
      uilmImportCancelReviewHandler(
        () => ({ status: 404, body: importErrorBody("REVIEW_NOT_FOUND", "ReviewId") }),
        calls.cancel,
      ),
    );
    const user = userEvent.setup();
    await renderDialog();
    await startReview(user);
    await user.click(screen.getByTestId("import-cancel-analysis"));
    await waitFor(() => expect(calls.cancel).toHaveLength(1));
    await act(() => delay(50));
    expect(mocks.showErrorToast).not.toHaveBeenCalled();

    server.use(
      uilmImportCancelReviewHandler(
        () => ({ status: 500, body: { isSuccess: false, errors: { general: "Cancel failed" } } }),
        calls.cancel,
      ),
    );
    await user.click(reviewButton());
    await screen.findByTestId("import-analysing");
    await user.click(screen.getByTestId("import-cancel-analysis"));
    await waitFor(() => expect(mocks.showErrorToast).toHaveBeenCalled());
  });

  it("imports with the id, hash and fingerprint of the ready status (H7)", async () => {
    server.use(
      uilmImportReviewHandler(
        (body) => ({
          body: exampleReview({
            reviewId: body.reviewId,
            contentHash: "hash-ready",
            reviewFingerprint: "fingerprint-ready",
          }),
        }),
        calls.status,
      ),
    );
    const user = userEvent.setup();
    await renderDialog();
    await openReview(user);
    await user.click(importButton());
    await screen.findByTestId("import-started");
    expect(calls.apply[0]).toMatchObject({
      fileId: "file-1",
      reviewId: "review-1",
      contentHash: "hash-ready",
      reviewFingerprint: "fingerprint-ready",
    });
  });
});

describe("ImportKeysDialog — reopen (#305 §4 Reopen)", () => {
  it("checks for an earlier review while it opens", async () => {
    let release!: () => void;
    const gate = new Promise<void>((resolve) => (release = resolve));
    server.use(
      http.post(/UilmImportOpenReview$/, async () => {
        await gate;
        return HttpResponse.json(importErrorBody("REVIEW_NOT_FOUND", "ReviewId"), { status: 404 });
      }),
    );
    const { wrapper: Wrapper } = createQueryWrapper();
    render(
      <Wrapper>
        <Dialog open onOpenChange={vi.fn()}>
          <ImportKeysDialog dialogTitle="Import Keys" projectKey="pk" />
        </Dialog>
      </Wrapper>,
    );
    const loading = await screen.findByTestId("import-loading-open-review");
    expect(loading).toBe(screen.getByRole("status"));
    expect(loading).toHaveAttribute("aria-live", "polite");
    expect(loading).toHaveTextContent("Checking for an earlier review…");
    expect(reviewButton()).toBeDisabled();
    release();
    await waitFor(() => expect(fileInput()).toBeInTheDocument());
  });

  it("opens an analysing review on Review changes in its state (H4)", async () => {
    server.use(
      uilmImportOpenReviewHandler(
        () => ({
          body: analysingReview({ reviewId: "r-open", fileId: "f-open", fileName: "big.csv" }),
        }),
        calls.open,
      ),
    );
    const { onReviewStarted } = await renderDialog();
    expect(calls.open).toEqual([{}]);
    expect(await screen.findByTestId("import-analysing-file")).toHaveTextContent("big.csv");
    expect(onReviewStarted).toHaveBeenCalledWith("r-open", "big.csv");
    expect(importButton()).toBeDisabled();

    act(() => dispatchImportNotification(reviewNotification("r-open", true)));
    await screen.findByTestId("import-review-summary");
    expect(calls.status).toEqual([{ reviewId: "r-open" }]);
  });

  it("opens a ready review on its key list and imports it without uploading; Back has no file (H4)", async () => {
    server.use(
      uilmImportOpenReviewHandler(
        () => ({
          body: exampleReview({ reviewId: "r-open", fileId: "f-open", fileName: "big.csv" }),
        }),
        calls.open,
      ),
    );
    const user = userEvent.setup();
    const { onReviewStarted } = await renderDialog();
    await screen.findByTestId("import-review-summary");
    await screen.findAllByTestId("import-review-key");
    expect(onReviewStarted).not.toHaveBeenCalled();
    expect(calls.keys[0]).toMatchObject({ reviewId: "r-open", status: "changed", page: 1 });

    await user.click(screen.getByRole("button", { name: "Back" }));
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Choose file");
    expect(reviewButton()).toBeDisabled();
    expect(screen.queryByText("big.csv")).not.toBeInTheDocument();

    // A fresh dialog on the same open review imports it with the review's file.
    cleanup();
    const { onImportStarted } = await renderDialog();
    await screen.findAllByTestId("import-review-key");
    await user.click(importButton());
    await screen.findByTestId("import-started");
    expect(calls.apply[0]).toMatchObject({ fileId: "f-open", reviewId: "r-open" });
    expect(mocks.getPresignedUrl).not.toHaveBeenCalled();
    expect(onImportStarted).toHaveBeenCalledWith(expect.objectContaining({ fileName: "big.csv" }));
  });

  it("opens a failed review on the file step with its error, problems and file name; Review sends its file id without uploading (H14)", async () => {
    server.use(
      uilmImportOpenReviewHandler(
        () => ({
          body: failedReview("MISSING_COLUMNS", [{ row: 0, message: "KeyName" }], {
            reviewId: "r2",
            fileId: "f2",
            fileName: "keys.csv",
          }),
        }),
        calls.open,
      ),
    );
    const user = userEvent.setup();
    await renderDialog();
    const error = await screen.findByTestId("import-file-error");
    expect(error).toHaveTextContent("This file is missing required columns:");
    expect(within(error).getByRole("listitem")).toHaveTextContent("KeyName");
    expect(screen.getByText("keys.csv")).toBeInTheDocument();
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Choose file");
    // The reopened file is a placeholder of its name: its type, no size and no "Ready" status.
    const card = screen.getByTestId("import-chosen-file");
    expect(screen.getByTestId("import-chosen-file-meta")).toHaveTextContent(/^CSV$/);
    expect(within(card).queryByTestId("import-chosen-file-status")).not.toBeInTheDocument();
    expect(card).toHaveClass("border-error/40");
    expect(reviewButton()).not.toBeDisabled();

    await user.click(reviewButton());
    await screen.findByTestId("import-analysing");
    expect(calls.preview).toEqual([{ fileId: "f2" }]);
    expect(mocks.getPresignedUrl).not.toHaveBeenCalled();
    expect(mocks.uploadFile).not.toHaveBeenCalled();
  });

  it("uploads another file chosen after a reopened failure, and removing the shown file cancels nothing (D17)", async () => {
    server.use(
      uilmImportOpenReviewHandler(
        () => ({
          body: failedReview("ANALYSIS_TIMED_OUT", [], {
            reviewId: "r2",
            fileId: "f2",
            fileName: "keys.csv",
          }),
        }),
        calls.open,
      ),
    );
    const user = userEvent.setup();
    await renderDialog();
    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(
      "Analysing the file took too long. Try again.",
    );

    await user.click(screen.getByRole("button", { name: /remove/i }));
    expect(screen.queryByText("keys.csv")).not.toBeInTheDocument();
    expect(screen.queryByTestId("import-file-error")).not.toBeInTheDocument();
    expect(calls.cancel).toHaveLength(0);

    await chooseFile(user);
    await user.click(reviewButton());
    await screen.findByTestId("import-analysing");
    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
    expect(calls.preview).toEqual([{ fileId: "file-1" }]);
  });

  it("goes back to the file step with the review's file when a reopened analysing review fails (C3)", async () => {
    server.use(
      uilmImportOpenReviewHandler(
        () => ({
          body: analysingReview({ reviewId: "r-open", fileId: "f-open", fileName: "big.csv" }),
        }),
        calls.open,
      ),
      uilmImportReviewHandler(
        () => ({
          body: failedReview("ANALYSIS_TIMED_OUT", [], {
            reviewId: "r-open",
            fileId: "f-open",
            fileName: "big.csv",
          }),
        }),
        calls.status,
      ),
    );
    const user = userEvent.setup();
    await renderDialog();
    await finishAnalysis("r-open", false);
    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(
      "Analysing the file took too long. Try again.",
    );
    expect(screen.getByText("big.csv")).toBeInTheDocument();
    await user.click(reviewButton());
    await waitFor(() => expect(calls.preview).toEqual([{ fileId: "f-open" }]));
    expect(mocks.getPresignedUrl).not.toHaveBeenCalled();
  });

  it.each([
    ["no open review (404)", 404],
    ["a failed lookup (500)", 500],
  ])("opens the empty file step on %s (C18)", async (_label, status) => {
    server.use(
      uilmImportOpenReviewHandler(
        () => ({ status, body: importErrorBody("REVIEW_NOT_FOUND", "ReviewId") }),
        calls.open,
      ),
    );
    await renderDialog();
    expect(calls.open).toHaveLength(1);
    expect(fileInput()).toBeInTheDocument();
    expect(screen.queryByTestId("import-file-error")).not.toBeInTheDocument();
    expect(reviewButton()).toBeDisabled();
    expect(mocks.showErrorToast).not.toHaveBeenCalled();
  });
});

describe("ImportKeysDialog — storage limit (#305 H10, C11)", () => {
  it.each([
    ["a 5 MB Default configuration", [{ name: "Default", maxFileSizeInBytes: 5 * MB }], false, 5],
    ["no size on the Default configuration", [{ name: "Default" }], false, 5],
    [
      "a 100 MB Default configuration",
      [{ name: "Default", maxFileSizeInBytes: 100 * MB }],
      false,
      49,
    ],
    ["unreadable configurations", undefined, true, 49],
    ["no Default configuration", [{ name: "Other", maxFileSizeInBytes: MB }], false, 49],
  ])("shows max %s on the file step (%#)", async (_label, data, isError, size) => {
    mocks.storageConfigurations.mockReturnValue({ data, isError });
    await renderDialog();
    expect(screen.getByText(`JSON, CSV, XLSX · one file · max ${size} MB`)).toBeInTheDocument();
  });

  it("refuses a file over a smaller storage limit inline, naming the limit, without uploading", async () => {
    mocks.storageConfigurations.mockReturnValue({
      data: [{ name: "Default", maxFileSizeInBytes: 5 * MB }],
      isError: false,
    });
    await renderDialog();
    const big = keysJson();
    Object.defineProperty(big, "size", { value: 6 * MB });
    fireEvent.change(fileInput(), { target: { files: [big] } });
    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(
      "This file is larger than your project's storage limit (5 MB). A project admin can raise it in Storage settings.",
    );
    expect(reviewButton()).toBeDisabled();
    expect(mocks.getPresignedUrl).not.toHaveBeenCalled();
  });

  it.each([
    [
      "naming the limit when it is known",
      [{ name: "Default", maxFileSizeInBytes: 5 * MB }],
      false,
      "This file is larger than your project's storage limit (5 MB). A project admin can raise it in Storage settings.",
    ],
    [
      "without a number when the limit is unknown",
      undefined,
      true,
      "This file is larger than your project's storage limit. A project admin can raise it in Storage settings.",
    ],
  ])("says Storage refused the upload for its size, %s", async (_label, data, isError, text) => {
    mocks.storageConfigurations.mockReturnValue({ data, isError });
    mocks.getPresignedUrl.mockResolvedValue({
      isSuccess: true,
      fileId: "file-1",
      fileVersionId: "v1",
      uploadUrl: "https://storage.test/upload",
      uploadCompletionRequired: true,
    });
    mocks.completeUpload.mockResolvedValue({
      verificationStatus: "Rejected",
      rejectionReason: "actual_size_exceeds_maximum_allowed",
    });
    const user = userEvent.setup();
    await renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(text);
    expect(mocks.showErrorToast).not.toHaveBeenCalled();
    expect(calls.preview).toHaveLength(0);
    expect(screen.getByText("keys.json")).toBeInTheDocument();
  });
});
