import "@/modules/localization/i18n";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { JsonBodyType } from "msw";
import { setupServer } from "msw/node";
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import type {
  ILanguageConfig,
  ILanguageImportPreviewRequest,
  IModuleGets,
} from "@/modules/localization/models/language";
import { createQueryWrapper } from "@/modules/localization/test-utils/query-wrapper";
import {
  analysingReview,
  dispatchImportNotification,
  exampleReview,
  failedReview,
  reviewNotification,
} from "@/modules/localization/test-utils/helpers/import-result";
import {
  importErrorBody,
  uilmImportCancelReviewHandler,
  uilmImportHandler,
  uilmImportOpenReviewHandler,
  uilmImportPreviewHandler,
  uilmImportReviewHandler,
  uilmImportReviewKeysHandler,
} from "@/modules/localization/test-utils/msw/localization-handler";
import tools from "@/modules/localization/i18n/localization.tools.en.json";

/**
 * #416 §4 and §6.4: the XLF settings of the Import keys dialog. English codes only: the project has
 * en-US (default) and en-GB, and the modules web and app.
 */

const LANGUAGES: ILanguageConfig[] = [
  { itemId: "l1", languageName: "English", languageCode: "en-US", isDefault: true },
  { itemId: "l2", languageName: "British English", languageCode: "en-GB", isDefault: false },
];
const MODULES = [
  { itemId: "m-web", moduleName: "web" },
  { itemId: "m-app", moduleName: "app" },
] as IModuleGets[];

const mocks = vi.hoisted(() => ({
  showErrorToast: vi.fn(),
  getPresignedUrl: vi.fn(),
  uploadFile: vi.fn(),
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
  useCompleteUpload: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
vi.mock("@blocks-storage/hooks/use-storage-configuration", () => ({
  useGetStorageConfigurations: () => mocks.storageConfigurations(),
}));
vi.mock("@/modules/localization/hooks/use-language-manager", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/modules/localization/hooks/use-language-manager")>()),
  useGetLanguages: () => ({ data: LANGUAGES }),
  useGetLanguageModules: () => ({ data: MODULES }),
}));

import ImportKeysDialog from "./import-file-modal";

const server = setupServer();
beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterEach(() => server.resetHandlers());
afterAll(() => server.close());

let previews: ILanguageImportPreviewRequest[];
let openReview: () => { status?: number; body: JsonBodyType } | null;

beforeEach(() => {
  vi.clearAllMocks();
  previews = [];
  openReview = () => null;
  mocks.storageConfigurations.mockReturnValue({
    data: [{ name: "Default", maxFileSizeInBytes: 100 * 1024 * 1024 }],
    isError: false,
  });
  mocks.getPresignedUrl.mockResolvedValue({
    isSuccess: true,
    fileId: "file-1",
    uploadUrl: "https://storage.test/upload",
    uploadCompletionRequired: false,
  });
  mocks.uploadFile.mockResolvedValue(undefined);
  server.use(
    uilmImportPreviewHandler(
      (body) => ({ body: analysingReview({ fileId: body.fileId }) }),
      previews as { fileId: string }[],
    ),
    uilmImportReviewHandler(),
    uilmImportOpenReviewHandler(
      () => openReview() ?? { status: 404, body: importErrorBody("REVIEW_NOT_FOUND", "ReviewId") },
    ),
    uilmImportCancelReviewHandler(),
    uilmImportReviewKeysHandler(),
    uilmImportHandler(),
  );
});

async function renderDialog() {
  const { wrapper: Wrapper } = createQueryWrapper();
  render(
    <Wrapper>
      <Dialog open onOpenChange={vi.fn()}>
        <ImportKeysDialog dialogTitle="Import Keys" projectKey="pk" />
      </Dialog>
    </Wrapper>,
  );
  await waitFor(() =>
    expect(screen.queryByTestId("import-loading-open-review")).not.toBeInTheDocument(),
  );
}

const fileInput = () => document.querySelector('input[type="file"]') as HTMLInputElement;
const reviewButton = () => screen.getByRole("button", { name: "Review changes" });
const xlf = (name: string, body = '<xliff version="1.2"/>') =>
  new File([body], name, { type: "application/x-xliff+xml" });
const settings = () => screen.getByRole("group", { name: "XLF settings" });
const languageField = () => screen.getByRole("combobox", { name: "Language" });
const moduleField = () => screen.getByRole("combobox", { name: "Module" });

const pick = (field: HTMLElement, option: string) => {
  fireEvent.click(field);
  fireEvent.click(screen.getByRole("option", { name: option }));
};

describe("Import keys — XLF settings (#416)", () => {
  it("accepts an .xlf, shows the XLF chip and the settings with the detected language (H5, H6)", async () => {
    const user = userEvent.setup();
    await renderDialog();

    expect(within(screen.getByTestId("import-dropzone")).getByText("XLF")).toBeInTheDocument();
    await user.upload(fileInput(), xlf("messages.en-GB.xlf"));

    expect(settings()).toBeInTheDocument();
    await waitFor(() => expect(languageField()).toHaveTextContent("British English (en-GB)"));
    expect(moduleField()).toHaveTextContent("Select a module");
    expect(screen.getByText(tools["IMPORT_KEYS_DIALOG.XLF_LANGUAGE_HELP"])).toBeInTheDocument();
    expect(reviewButton()).toBeDisabled();
    // Focus moves to Language when the settings appear (§4 states).
    expect(languageField()).toHaveFocus();
  });

  it("pre-selects nothing for an unknown file and keeps Review disabled until both are chosen (H6)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await user.upload(fileInput(), xlf("unknownlang.xlf"));

    expect(languageField()).toHaveTextContent("Select a language");
    pick(moduleField(), "web");
    expect(reviewButton()).toBeDisabled();
    pick(languageField(), "English (en-US)");
    expect(reviewButton()).toBeEnabled();
  });

  it("sends the language and the module id in the preview and shows the summary line (H7)", async () => {
    const user = userEvent.setup();
    server.use(
      uilmImportReviewHandler(() => ({
        body: exampleReview({
          fileName: "messages.xlf",
          format: "xlf",
          xlfLanguage: "en-US",
          xlfModuleId: "m-web",
          modules: [
            {
              moduleName: "web",
              moduleId: "m-web",
              isNew: false,
              newKeys: 2,
              changedKeys: 0,
              unchangedKeys: 1,
              blockedKeys: 0,
            },
          ],
        }),
      })),
    );
    await renderDialog();
    await user.upload(fileInput(), xlf("messages.xlf"));
    await waitFor(() => expect(languageField()).toHaveTextContent("English (en-US)"));
    pick(moduleField(), "web");
    await user.click(reviewButton());

    await waitFor(() => expect(previews).toHaveLength(1));
    expect(previews[0]).toEqual({ fileId: "file-1", xlfLanguage: "en-US", xlfModuleId: "m-web" });
    await screen.findByTestId("import-analysing");
    act(() => dispatchImportNotification(reviewNotification("review-1", true)));
    expect(await screen.findByTestId("import-review-xlf-summary")).toHaveTextContent(
      "XLF · Language: English (en-US) · Module: web",
    );
  });

  it("takes a new module name of 1 to 50 characters and sends it trimmed (H13)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await user.upload(fileInput(), xlf("messages.xlf"));
    pick(moduleField(), "New module…");

    const name = screen.getByRole("textbox", { name: "Module name" });
    await user.type(name, "m".repeat(51));
    expect(screen.getByTestId("import-xlf-module-name-error")).toHaveTextContent(
      "Module name must be 50 characters or fewer.",
    );
    expect(name).toHaveAttribute("aria-invalid", "true");
    expect(reviewButton()).toBeDisabled();

    await user.clear(name);
    await user.type(name, "  checkout ");
    await waitFor(() => expect(reviewButton()).toBeEnabled());
    await user.click(reviewButton());

    await waitFor(() => expect(previews).toHaveLength(1));
    expect(previews[0]).toEqual({
      fileId: "file-1",
      xlfLanguage: "en-US",
      xlfNewModuleName: "checkout",
    });
  });

  it("hides and clears the settings when the file is replaced by a JSON file (C16)", async () => {
    const user = userEvent.setup();
    await renderDialog();
    await user.upload(fileInput(), xlf("messages.xlf"));
    pick(moduleField(), "web");

    await user.click(screen.getByRole("button", { name: "Remove messages.xlf" }));
    await user.upload(fileInput(), new File(["[]"], "keys.json", { type: "application/json" }));

    expect(screen.queryByTestId("import-xlf-settings")).not.toBeInTheDocument();
    await user.click(reviewButton());
    await waitFor(() => expect(previews).toHaveLength(1));
    expect(previews[0]).toEqual({ fileId: "file-1" });
  });

  it("places a refused setting inline on its field and keeps the choices (C1)", async () => {
    const user = userEvent.setup();
    server.use(
      uilmImportPreviewHandler(
        () => ({ status: 400, body: importErrorBody("XLF_MODULE_NOT_FOUND", "XlfModule") }),
        previews as { fileId: string }[],
      ),
    );
    await renderDialog();
    await user.upload(fileInput(), xlf("messages.xlf"));
    pick(moduleField(), "app");
    await user.click(reviewButton());

    const error = await screen.findByTestId("import-xlf-module-error");
    expect(error).toHaveTextContent("This module no longer exists. Select another module.");
    expect(moduleField()).toHaveAttribute("aria-invalid", "true");
    expect(moduleField().getAttribute("aria-describedby")).toBe(error.id);
    expect(moduleField()).toHaveTextContent("app");
    expect(mocks.showErrorToast).not.toHaveBeenCalled();

    pick(moduleField(), "web");
    expect(screen.queryByTestId("import-xlf-module-error")).not.toBeInTheDocument();
  });

  it("returns a failed analysis to the file step with its reason, the file and the settings (C18)", async () => {
    const user = userEvent.setup();
    server.use(
      uilmImportReviewHandler(() => ({
        body: failedReview(
          "INVALID_FILE",
          [{ row: null, message: "Only XLIFF 1.2 files can be imported." }],
          { fileName: "keys.xlf", format: "xlf", xlfLanguage: "en-GB", xlfModuleId: "m-app" },
        ),
      })),
    );
    await renderDialog();
    await user.upload(fileInput(), xlf("keys.xlf"));
    pick(languageField(), "British English (en-GB)");
    pick(moduleField(), "app");
    await user.click(reviewButton());
    await screen.findByTestId("import-analysing");
    act(() => dispatchImportNotification(reviewNotification("review-1", false)));

    expect(await screen.findByTestId("import-file-error")).toHaveTextContent(
      "Only XLIFF 1.2 files can be imported.",
    );
    expect(screen.getByText("keys.xlf")).toBeInTheDocument();
    expect(languageField()).toHaveTextContent("British English (en-GB)");
    expect(moduleField()).toHaveTextContent("app");
  });

  it("reopens an XLF review with its file name, language and new module (H16)", async () => {
    openReview = () => ({
      body: exampleReview({
        fileName: "messages.en-GB.xlf",
        format: "xlf",
        xlfLanguage: "en-GB",
        xlfNewModuleName: "checkout",
        modules: [
          {
            moduleName: "checkout",
            moduleId: null,
            isNew: true,
            newKeys: 3,
            changedKeys: 0,
            unchangedKeys: 0,
            blockedKeys: 0,
          },
        ],
      }),
    });
    await renderDialog();

    expect(await screen.findByTestId("import-review-file-name")).toHaveTextContent(
      "messages.en-GB.xlf",
    );
    expect(screen.getByTestId("import-review-xlf-summary")).toHaveTextContent(
      "XLF · Language: British English (en-GB) · Module: checkout (new)",
    );
  });

  it("takes every new text from localization.tools (C19)", () => {
    const keys = Object.keys(tools).filter((key) => key.includes("XLF"));
    expect(keys).toEqual(
      expect.arrayContaining([
        "EXPORT_KEY.XLF_HELP",
        "IMPORT_KEYS_DIALOG.XLF_SETTINGS",
        "IMPORT_KEYS_DIALOG.XLF_SUMMARY",
        "IMPORT_KEYS_DIALOG.ERROR_XLF_LANGUAGE_REQUIRED",
        "IMPORT_KEYS_DIALOG.ERROR_XLF_LANGUAGE_UNKNOWN",
        "IMPORT_KEYS_DIALOG.ERROR_XLF_MODULE_REQUIRED",
        "IMPORT_KEYS_DIALOG.ERROR_XLF_MODULE_NOT_FOUND",
      ]),
    );
  });
});
