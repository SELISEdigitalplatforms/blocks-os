import type { ComponentProps } from "react";
import "@/modules/localization/i18n";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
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
  dispatchImportNotification,
  exampleImportResult,
  exampleReview,
  exampleReviewKeysPage,
  importNotification,
  unchangedReview,
} from "@/modules/localization/test-utils/helpers/import-result";
import {
  importErrorBody,
  UILM_IMPORT_REVIEW_KEYS_PATTERN,
  uilmImportHandler,
  uilmImportPreviewHandler,
  uilmImportReviewKeysHandler,
} from "@/modules/localization/test-utils/msw/localization-handler";

const mocks = vi.hoisted(() => ({
  showErrorToast: vi.fn(),
  getPresignedUrl: vi.fn(),
  uploadFile: vi.fn(),
  completeUpload: vi.fn(),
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

import {
  buildModuleBadgeColorMap,
  getModuleBadgeColorClass,
} from "@/modules/localization/utils/module-badge";
import ImportKeysDialog from "./import-file-modal";

// The three endpoints are served by MSW; the real service, hooks and HTTP client run.
const server = setupServer();
beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => server.resetHandlers());
afterAll(() => server.close());

type Calls = {
  preview: { fileId: string }[];
  keys: ILanguageImportReviewKeysRequest[];
  apply: IImportFile[];
};

let calls: Calls;

const useDefaultHandlers = () =>
  server.use(
    uilmImportPreviewHandler(undefined, calls.preview),
    uilmImportReviewKeysHandler(undefined, calls.keys),
    uilmImportHandler(undefined, calls.apply),
  );

beforeEach(() => {
  vi.clearAllMocks();
  calls = { preview: [], keys: [], apply: [] };
  mocks.getPresignedUrl.mockResolvedValue({
    isSuccess: true,
    fileId: "file-1",
    uploadUrl: "https://storage.test/upload",
    uploadCompletionRequired: false,
  });
  mocks.uploadFile.mockResolvedValue(undefined);
  useDefaultHandlers();
});

function renderDialog(props: Partial<ComponentProps<typeof ImportKeysDialog>> = {}) {
  const onClose = vi.fn();
  const onImportStarted = vi.fn();
  const onImportRequestFailed = vi.fn();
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
          {...props}
        />
      </Dialog>
    </Wrapper>,
  );
  return { onClose, onImportStarted, onImportRequestFailed };
}

const fileInput = () => document.querySelector('input[type="file"]') as HTMLInputElement;
const keysJson = () => new File(["[]"], "keys.json", { type: "application/json" });
const dialog = () => screen.getByTestId("import-keys-dialog");
const reviewButton = () => screen.getByRole("button", { name: "Review changes" });

async function chooseFile(user: ReturnType<typeof userEvent.setup>, file = keysJson()) {
  await user.upload(fileInput(), file);
  await waitFor(() => expect(reviewButton()).not.toBeDisabled());
}

async function openReview(user: ReturnType<typeof userEvent.setup>) {
  await chooseFile(user);
  await user.click(reviewButton());
  await screen.findByTestId("import-review-summary");
  await screen.findAllByTestId("import-review-key");
}

const importButton = () => screen.getByTestId("import-keys-submit");

describe("ImportKeysDialog — choose file", () => {
  it("opens on step 0 with the note, a single-file dropzone, the template control and a disabled Review (H1, H11)", () => {
    renderDialog();
    const steps = screen.getByRole("list", { name: "Import steps" });
    expect(within(steps).getByText("Choose file").closest("li")).toHaveAttribute(
      "aria-current",
      "step",
    );
    expect(screen.getByTestId("import-format-note")).toHaveTextContent("JSON format");
    expect(screen.getByText("JSON, CSV, XLSX · one file · max 10 MB")).toBeInTheDocument();
    expect(fileInput()).not.toHaveAttribute("multiple");
    expect(fileInput().accept.split(",")).toEqual(
      expect.arrayContaining([".json", ".csv", ".xlsx"]),
    );
    expect(fileInput().accept).not.toContain(".xlf");
    expect(screen.getByRole("combobox", { name: "Template format" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Download template" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Cancel" })).toBeInTheDocument();
    expect(reviewButton()).toBeDisabled();
    expect(dialog()).toHaveClass("w-[min(96vw,1100px)]", "max-w-none");
    expect(dialog()).not.toHaveClass("sm:max-w-[640px]");
  });

  it("refuses an .xlf, two files, or a file over 10 MB without uploading (C1)", async () => {
    renderDialog();
    fireEvent.change(fileInput(), {
      target: {
        files: [new File(["<xliff/>"], "messages.de.xlf", { type: "application/x-xliff+xml" })],
      },
    });
    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({
        errors: expect.stringMatching(/file type/i),
      }),
    );

    mocks.showErrorToast.mockClear();
    const big = keysJson();
    Object.defineProperty(big, "size", { value: 10 * 1024 * 1024 + 1 });
    fireEvent.change(fileInput(), { target: { files: [big] } });
    await waitFor(() => expect(mocks.showErrorToast).toHaveBeenCalled());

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
    renderDialog();
    await chooseFile(user, new File(["[]"], "KEYS.JSON", { type: "application/json" }));
    expect(screen.getByText("KEYS.JSON")).toBeInTheDocument();
    expect(mocks.showErrorToast).not.toHaveBeenCalled();
  });

  it("describes and downloads the template of the chosen format (H10)", async () => {
    const fetchMock = vi.fn().mockResolvedValue({ ok: true, blob: async () => new Blob(["x"]) });
    vi.stubGlobal("fetch", fetchMock);
    const createObjectURL = vi.fn(() => "blob:x");
    const revokeObjectURL = vi.fn();
    Object.assign(window.URL, { createObjectURL, revokeObjectURL });
    try {
      renderDialog();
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
    renderDialog();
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
    renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(
      "This file has more than 20,000 keys. Split it and import each part.",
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
    renderDialog();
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
    renderDialog();
    await chooseFile(user);
    const button = reviewButton();
    fireEvent.click(button);
    fireEvent.click(button);
    await screen.findByTestId("import-review-summary");
    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
    expect(calls.preview).toHaveLength(1);
  });

  it("never imports when cancelled on step 0 or step 1 (C11)", async () => {
    const user = userEvent.setup();
    const { onClose, onImportStarted } = renderDialog();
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
    renderDialog();
    await openReview(user);

    expect(mocks.getPresignedUrl).toHaveBeenCalledWith(
      expect.objectContaining({ name: "keys.json", projectKey: "pk" }),
    );
    expect(mocks.uploadFile).toHaveBeenCalledTimes(1);
    expect(calls.preview).toEqual([{ fileId: "file-1" }]);
    await waitFor(() => expect(screen.getByTestId("import-step-heading")).toHaveFocus());
    expect(screen.getByTestId("import-step-heading")).toHaveTextContent("Review changes");
    expect(dialog()).toHaveClass("w-[min(96vw,1100px)]", "max-w-none");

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
      uilmImportPreviewHandler(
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
        calls.preview,
      ),
      uilmImportReviewKeysHandler(
        (body) => ({ body: exampleReviewKeysPage(body, many) }),
        calls.keys,
      ),
    );
    const user = userEvent.setup();
    renderDialog();
    await openReview(user);
    expect(calls.keys.at(-1)).toMatchObject({ status: "new", page: 1 });
    expect(screen.getAllByTestId("import-review-key")).toHaveLength(50);
    expect(screen.getByTestId("import-review-total")).toHaveTextContent("120 keys match.");
    expect(screen.getByText("Page 1 of 3")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /next/i }));
    await waitFor(() => expect(calls.keys.at(-1)).toMatchObject({ page: 2 }));
    await screen.findByText("Page 2 of 3");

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
    renderDialog();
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
    renderDialog();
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
    renderDialog();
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
    renderDialog({ languageModules });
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
    renderDialog();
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
      uilmImportPreviewHandler(
        () => ({
          body: exampleReview({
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
        calls.preview,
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
    renderDialog();
    await openReview(user);

    const moduleBadge = within(screen.getByTestId("import-review-modules")).getByTestId(
      "import-review-module-badge",
    );
    expect(moduleBadge).toHaveAttribute("title", longModule);
    expect(moduleBadge).toHaveClass("truncate", "max-w-full");
    const keyName = await screen.findByTestId("import-review-key-name");
    expect(keyName).toHaveTextContent(longKey);
    expect(keyName).toHaveClass("break-all", "min-w-0");
    expect(dialog()).toHaveClass("w-[min(96vw,1100px)]");
  });

  it("keeps field focus rings flush, keyboard-only and unclipped", async () => {
    const user = userEvent.setup();
    renderDialog();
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
    renderDialog();
    await openReview(user);
    await user.click(screen.getByRole("button", { name: "Back" }));
    await waitFor(() => expect(screen.getByTestId("import-step-heading")).toHaveFocus());
    expect(screen.getByText("keys.json")).toBeInTheDocument();
    await user.click(reviewButton());
    await screen.findByTestId("import-review-summary");
    expect(mocks.getPresignedUrl).toHaveBeenCalledTimes(1);
    expect(calls.preview).toHaveLength(2);
  });

  it("disables the import of a review with nothing to import (C6)", async () => {
    server.use(uilmImportPreviewHandler(() => ({ body: unchangedReview() })));
    const user = userEvent.setup();
    renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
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
        return { body: exampleReview({ reviewId: first ? "review-1" : "review-2" }) };
      }, calls.preview),
    );
    const user = userEvent.setup();
    renderDialog();
    await chooseFile(user);
    await user.click(reviewButton());
    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({
        errors: "The review expired. It has been run again.",
      }),
    );
    await waitFor(() => expect(calls.preview).toHaveLength(2));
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
    renderDialog();
    await openReview(user);

    const [lengthOnly, valueChange] = screen.getAllByTestId("import-review-key");
    expect(within(lengthOnly).getByText("Only the character length changes.")).toBeInTheDocument();
    expect(within(valueChange).queryByText("Only the character length changes.")).toBeNull();
  });
});

describe("ImportKeysDialog — import and result", () => {
  it("imports with the review fields, then shows the correlated result (H7, H8, C9)", async () => {
    const user = userEvent.setup();
    const { onImportStarted, onImportRequestFailed } = renderDialog();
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
    expect(dialog()).toHaveClass("w-[min(96vw,1100px)]", "max-w-none");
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
    renderDialog();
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
        () =>
          calls.preview.length === 1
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
        calls.preview,
      ),
    );
    const user = userEvent.setup();
    const { onImportRequestFailed } = renderDialog();
    await openReview(user);
    await user.click(importButton());

    await waitFor(() =>
      expect(mocks.showErrorToast).toHaveBeenCalledWith({
        errors: "Keys or the file changed after your review. The review has been updated.",
      }),
    );
    expect(onImportRequestFailed).toHaveBeenCalledWith(calls.apply[0].messageCoRelationId);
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
    const { onImportStarted } = renderDialog();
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
    const { onImportStarted, onImportRequestFailed } = renderDialog();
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
