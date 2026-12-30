import type { ReactElement } from "react";
import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { buildSchema, introspectionFromSchema } from "graphql";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, Route, Routes, useLocation } from "react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";

const executeGraphQL = vi.fn();
const presign = vi.fn();
const putFile = vi.fn();
const completeUpload = vi.fn();
const storageConfigurations = vi.hoisted(() => ({
  current: {
    isLoading: false,
    isError: false,
    data: [{ name: "Default" }] as unknown[] | undefined,
  },
  calls: 0,
}));
const toastMock = vi.hoisted(() => ({ toast: vi.fn(), showErrorToast: vi.fn() }));

vi.mock("@/modules/data/data-gateway/hooks/use-configuration", async () => ({
  ...(await vi.importActual<typeof import("@/modules/data/data-gateway/hooks/use-configuration")>(
    "@/modules/data/data-gateway/hooks/use-configuration",
  )),
  useExecuteGraphQL: () => ({ mutateAsync: executeGraphQL }),
  useSchemaDataExport: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));

vi.mock("@seliseblocks/genesis-os", async () => {
  const actual = await vi.importActual<typeof import("@seliseblocks/genesis-os")>(
    "@seliseblocks/genesis-os",
  );
  const project = { selectedProject: { tenantSlug: "slug1", tenantId: "project-1" } };
  return {
    ...actual,
    useProjectStore: Object.assign(() => project, { getState: () => project }),
  };
});

vi.mock("@/modules/data/storage/hooks/use-storage-configuration", () => ({
  useGetStorageConfigurations: () => {
    storageConfigurations.calls += 1;
    return storageConfigurations.current;
  },
}));
vi.mock("@/modules/data/storage/hooks/use-storage-file", () => ({
  useGetPreSignedUrlForUpload: () => ({ mutateAsync: presign }),
  useUploadFile: () => ({ mutateAsync: putFile }),
  useCompleteUpload: () => ({ mutateAsync: completeUpload }),
}));
vi.mock("@/modules/data/hooks/use-scoped-path", () => ({ useStoragePath: () => "/p1/storage" }));
vi.mock("@/hooks/use-toast", async () => ({
  ...(await vi.importActual<typeof import("@/hooks/use-toast")>("@/hooks/use-toast")),
  toast: toastMock.toast,
  showErrorToast: toastMock.showErrorToast,
}));

import { SchemaDataTab } from "@/modules/data/data-gateway/components/schema-data/schema-data-tab";
import { configurationService } from "@/modules/data/data-gateway/services/configuration.service";
import { storageService } from "@/modules/data/storage/services/storage.service";

const PRODUCT_SDL = /* GraphQL */ `
  type Query {
    getProducts(input: ProductInput): ProductResult
  }
  input ProductInput {
    pageNo: Int
    pageSize: Int
    filter: String
    sort: String
  }
  type ProductResult {
    totalCount: Int
    items: [Product]
  }
  type Product {
    ItemId: String
    Name: String
    Price: Int
    Active: Boolean
    Category: String
    Secret: String
    Tags: [String]
  }
  input ProductUpdateInput {
    Name: String
    Price: Int
    Active: Boolean
    Category: String
    Secret: String
    Tags: [String]
  }
  input ProductInsertInput {
    ItemId: String
    Name: String
    Price: Int
    Active: Boolean
    Category: String
    Secret: String
    Tags: [String]
  }
`;
const introspection = () => ({ data: introspectionFromSchema(buildSchema(PRODUCT_SDL)) });
const fields = ["Name", "Price", "Active", "Category", "Secret"].map((name) => ({
  name,
  isArray: false,
}));
const rows = (items: Record<string, unknown>[], totalCount = items.length) => ({
  data: { getProducts: { items, totalCount } },
});

const importData = vi.spyOn(configurationService, "importData");
const getFile = vi.spyOn(storageService.file, "getFileByFileId");
const formSubmit = vi.fn((event: Event) => event.preventDefault());

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

type TabProps = Partial<Parameters<typeof SchemaDataTab>[0]>;

function tree(props: TabProps = {}): ReactElement {
  const queryClient = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
  return (
    <MemoryRouter initialEntries={["/p1/data-gateway/Product"]}>
      <QueryClientProvider client={queryClient}>
        <TooltipProvider>
          <LocationProbe />
          <Routes>
            <Route
              path="*"
              element={
                <form onSubmit={(event) => formSubmit(event.nativeEvent)}>
                  <SchemaDataTab
                    schemaName="Product"
                    fields={fields}
                    previewData={{}}
                    rawIntrospection={introspection()}
                    isLive
                    referenceFieldPaths={new Set(["Category"])}
                    {...props}
                  />
                </form>
              }
            />
          </Routes>
        </TooltipProvider>
      </QueryClientProvider>
    </MemoryRouter>
  );
}

const renderTab = (props: TabProps = {}) => render(tree(props));
const importButton = () => screen.getByRole("button", { name: "Import data" });
const dialog = () => screen.getByRole("dialog");
const primary = () => within(dialog()).getByTestId("data-import-submit");
const cancel = () => within(dialog()).getByTestId("data-import-cancel");
const fileInput = () => screen.getByTestId("data-import-file-input") as HTMLInputElement;
const jsonFile = (text: string, name = "Product_sample.json") =>
  new File([text], name, { type: "application/json" });
const SAMPLE = JSON.stringify([{ Name: "A" }, { Name: "B" }]);

/** The `data-import` window event the notification socket dispatches. */
function notify(payload: Record<string, unknown>) {
  act(() => {
    window.dispatchEvent(
      new CustomEvent("data-import", {
        detail: { message: { denormalizedPayload: JSON.stringify(payload) } },
      }),
    );
  });
}
const resultOf = (correlationId: string, extra: Record<string, unknown> = {}) => ({
  IsSuccess: true,
  SchemaName: "Product",
  FileId: "f-1",
  CorrelationId: correlationId,
  ImportedCount: 2,
  ErrorCode: null,
  TotalErrorCount: 0,
  Errors: [],
  ...extra,
});
const correlationId = () => importData.mock.calls.at(-1)![0].messageCoRelationId;

async function openModal(user = userEvent.setup()) {
  await waitFor(() => expect(importButton()).not.toHaveAttribute("aria-disabled"));
  await user.click(importButton());
  await screen.findByRole("dialog");
  return user;
}

async function chooseFile(user: ReturnType<typeof userEvent.setup>, file: File) {
  await user.upload(fileInput(), file);
  await within(dialog()).findByText(file.name);
}

async function startImport(user = userEvent.setup(), file = jsonFile(SAMPLE)) {
  await openModal(user);
  await chooseFile(user, file);
  await user.click(primary());
  await screen.findByTestId("data-import-running");
  return user;
}

const toastTexts = () =>
  toastMock.toast.mock.calls.map(([options]) => `${options.title} | ${options.description}`);

describe("Data tab import (#386)", () => {
  beforeEach(() => {
    executeGraphQL.mockReset().mockResolvedValue(rows([{ ItemId: "1", Name: "Row A" }]));
    presign.mockReset().mockResolvedValue({
      isSuccess: true,
      errors: null,
      fileId: "f-1",
      uploadUrl: "https://storage.example/upload",
      requiredHeaders: {},
    });
    putFile.mockReset().mockResolvedValue(undefined);
    completeUpload.mockReset();
    importData
      .mockReset()
      .mockResolvedValue({ isSuccess: true, data: { acknowledged: true, itemId: "f-1" } });
    getFile.mockReset().mockResolvedValue({
      itemId: "f-1",
      parentDirectoryID: "dir-9",
      name: "Product_sample.json",
    } as never);
    storageConfigurations.current = {
      isLoading: false,
      isError: false,
      data: [{ name: "Default" }],
    };
    storageConfigurations.calls = 0;
    toastMock.toast.mockReset();
    toastMock.showErrorToast.mockReset();
    formSubmit.mockClear();
  });

  afterEach(() => {
    expect(formSubmit).not.toHaveBeenCalled();
  });

  describe("toolbar button", () => {
    it("is enabled for a live schema without records, between Export data and Refresh, and reads nothing before it opens (H1, P-d)", async () => {
      executeGraphQL.mockResolvedValue(rows([]));
      renderTab();
      await screen.findByText("No data found");
      expect(importButton()).not.toHaveAttribute("aria-disabled");
      expect(importButton()).toHaveAttribute("type", "button");
      expect(importButton()).toHaveAttribute("title", "Import data");
      expect(importButton().parentElement?.previousElementSibling).toBe(
        screen.getByRole("button", { name: "Export data" }),
      );
      expect(importButton().parentElement?.nextElementSibling).toBe(
        screen.getByRole("button", { name: "Refresh data" }),
      );
      expect(storageConfigurations.calls).toBe(0);
      expect(presign).not.toHaveBeenCalled();
      expect(importData).not.toHaveBeenCalled();
    });

    it.each([
      [
        false,
        introspection(),
        "This schema isn't in the published version. Publish it to edit or delete records.",
      ],
      [
        null,
        { data: introspectionFromSchema(buildSchema("type Query { getOthers: String }")) },
        "Nothing is published for this schema yet. Publish it to edit or delete records.",
      ],
      [
        true,
        { data: introspectionFromSchema(buildSchema("type Query { getOthers: String }")) },
        "The published schema doesn't include this schema yet.",
      ],
    ])(
      "is disabled with the Edit action's reason when isLive=%s and the schema is not live (C1)",
      async (isLive, raw, reason) => {
        renderTab({ isLive, rawIntrospection: raw });
        await screen.findByText("Row A");
        expect(importButton()).toHaveAttribute("aria-disabled", "true");
        const describedBy = importButton().getAttribute("aria-describedby")!;
        expect(document.getElementById(describedBy)).toHaveTextContent(reason);
      },
    );

    it("stays enabled for a live schema while the introspection loads (C2, D15)", async () => {
      renderTab({ rawIntrospection: undefined, introspectionPending: true });
      await waitFor(() => expect(importButton()).not.toHaveAttribute("aria-disabled"));
    });
  });

  describe("modal", () => {
    it("shows the title, notes, sample link, drop zone and Cancel and Import, with Import disabled until a file is chosen (H2, H3, Q2)", async () => {
      renderTab();
      await openModal();
      expect(
        within(dialog()).getByRole("heading", { name: "Import data into Product" }),
      ).toBeInTheDocument();
      expect(screen.getByTestId("data-import-notes")).toHaveTextContent(
        "The sample is built from the published schema.",
      );
      expect(screen.queryByText("Publish to include your latest changes.")).not.toBeInTheDocument();
      expect(within(dialog()).getByRole("button", { name: "Download sample JSON" })).toBeEnabled();
      expect(
        within(dialog()).getByRole("button", { name: "Choose a JSON file to import" }),
      ).toBeInTheDocument();
      expect(cancel()).toBeEnabled();
      expect(cancel()).toHaveTextContent("Cancel");
      expect(primary()).toHaveTextContent("Import");
      expect(primary()).toBeDisabled();
      expect(storageConfigurations.calls).toBeGreaterThan(0);
      for (const button of within(dialog()).getAllByRole("button")) {
        if (button.tagName === "BUTTON") expect(button).toHaveAttribute("type", "button");
      }
    });

    it("adds the unpublished note when the schema has unpublished changes (H3)", async () => {
      renderTab({ hasUnpublishedChanges: true });
      await openModal();
      expect(
        within(dialog()).getByText("Publish to include your latest changes."),
      ).toBeInTheDocument();
    });

    it("downloads the sample built from the published InsertInput, without a request (H4)", async () => {
      const createObjectURL = vi.fn((blob: Blob) => {
        void blob;
        return "blob:sample";
      });
      const original = { create: URL.createObjectURL, revoke: URL.revokeObjectURL };
      URL.createObjectURL = createObjectURL;
      URL.revokeObjectURL = vi.fn();
      const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});
      try {
        renderTab();
        const user = await openModal();
        const calls = executeGraphQL.mock.calls.length;
        await user.click(within(dialog()).getByRole("button", { name: "Download sample JSON" }));
        expect((click.mock.contexts[0] as HTMLAnchorElement).download).toBe("Product_sample.json");
        const text = await createObjectURL.mock.calls[0][0].text();
        expect(JSON.parse(text)).toEqual([
          { Name: "Sample text 1", Price: 1, Active: true, Secret: "Sample text 1", Tags: [] },
          { Name: "Sample text 2", Price: 2, Active: false, Secret: "Sample text 2", Tags: [] },
        ]);
        expect(executeGraphQL.mock.calls).toHaveLength(calls);
        expect(presign).not.toHaveBeenCalled();
      } finally {
        URL.createObjectURL = original.create;
        URL.revokeObjectURL = original.revoke;
        click.mockRestore();
      }
    });

    it.each([
      [true, "Loading the published schema…"],
      [
        false,
        "The published schema couldn't be loaded, so no sample can be made. Reload the page to try again.",
      ],
    ])(
      "disables the sample link with its reason when pending=%s and keeps Import usable (C2)",
      async (pending, reason) => {
        renderTab({ rawIntrospection: undefined, introspectionPending: pending });
        const user = await openModal();
        const link = within(dialog()).getByRole("button", { name: "Download sample JSON" });
        expect(link).toBeDisabled();
        expect(document.getElementById(link.getAttribute("aria-describedby")!)).toHaveTextContent(
          reason,
        );
        await chooseFile(user, jsonFile(SAMPLE));
        expect(primary()).toBeEnabled();
      },
    );

    it("keeps Import disabled while the storage limit loads (C13)", async () => {
      storageConfigurations.current = { isLoading: true, isError: false, data: undefined };
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      expect(primary()).toBeDisabled();
      const reason = document.getElementById(primary().getAttribute("aria-describedby")!);
      expect(reason).toHaveTextContent("Checking your project's storage limit…");
    });

    it("skips the browser storage check when the configurations can't be read (C13)", async () => {
      storageConfigurations.current = { isLoading: false, isError: true, data: undefined };
      renderTab();
      const user = await openModal();
      const big = jsonFile(SAMPLE);
      Object.defineProperty(big, "size", { value: 6_291_456 });
      await chooseFile(user, big);
      await user.click(primary());
      await screen.findByTestId("data-import-running");
      expect(presign).toHaveBeenCalledWith(expect.objectContaining({ sizeInBytes: 6_291_456 }));
    });
  });

  describe("browser checks and upload", () => {
    it("refuses a file over the default 5 MB storage limit with no request (C3, example 3)", async () => {
      renderTab();
      const user = await openModal();
      const big = jsonFile(SAMPLE);
      Object.defineProperty(big, "size", { value: 6_291_456 });
      await chooseFile(user, big);
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(
        "This file is larger than your project's storage allows. Raise Maximum File Size in Storage settings or split the file.",
      );
      expect(presign).not.toHaveBeenCalled();
      expect(importData).not.toHaveBeenCalled();
      expect(within(dialog()).getByText("Product_sample.json")).toBeInTheDocument();
    });

    it("accepts a file between 5 and 10 MB when the Default configuration allows it (H13)", async () => {
      storageConfigurations.current = {
        isLoading: false,
        isError: false,
        data: [{ name: "Default", maxFileSizeInBytes: 10_485_760 }],
      };
      renderTab();
      const user = await openModal();
      const big = jsonFile(SAMPLE);
      Object.defineProperty(big, "size", { value: 6_291_456 });
      await chooseFile(user, big);
      await user.click(primary());
      await screen.findByTestId("data-import-running");
      expect(presign).toHaveBeenCalledTimes(1);
    });

    it.each([
      [
        '{"Name":"A"}',
        "The file must be a JSON array of records, like the sample, or a data export of this schema.",
      ],
      ["[]", "The file has no records."],
      ['[{"Name":', "This file isn't valid JSON."],
      [
        JSON.stringify(Array.from({ length: 1001 }, () => ({}))),
        "The file has 1,001 records. At most 1,000 can be imported at once; split the file.",
      ],
    ])("refuses %s with its message and sends nothing (C3, example 6)", async (text, message) => {
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(text));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(message);
      expect(presign).not.toHaveBeenCalled();
    });

    it("refuses a file that is not .json when it is chosen", async () => {
      renderTab();
      await openModal(userEvent.setup({ applyAccept: false }));
      const user = userEvent.setup({ applyAccept: false });
      await user.upload(fileInput(), new File(["a"], "data.csv", { type: "text/csv" }));
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(
        "Choose one .json file.",
      );
      expect(primary()).toBeDisabled();
    });

    it.each([
      [
        { isSuccess: false, errors: { access: "forbidden" } },
        "You don't have permission to upload to the Data Gateway folder in Storage, so nothing was imported.",
      ],
      [
        { isSuccess: false, errors: { SizeInBytes: "declared_size_exceeds_maximum_allowed" } },
        "This file is larger than your project's storage allows.",
      ],
      [
        { isSuccess: false, errors: { Name: "bad" } },
        "Storage didn't accept the file, so nothing was imported.",
      ],
    ])("stops on a presign refusal without calling the endpoint (C4)", async (answer, message) => {
      presign.mockResolvedValue(answer);
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(message);
      expect(importData).not.toHaveBeenCalled();
    });

    it("stops when the completed upload is not Verified (C5)", async () => {
      presign.mockResolvedValue({
        isSuccess: true,
        fileId: "f-1",
        uploadUrl: "u",
        uploadCompletionRequired: true,
        fileVersionId: "v",
      });
      completeUpload.mockResolvedValue({ isSuccess: true, verificationStatus: "Quarantined" });
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(
        "Storage didn't accept the file, so nothing was imported.",
      );
      expect(importData).not.toHaveBeenCalled();
    });

    it("says when the PUT fails", async () => {
      putFile.mockRejectedValue(new Error("network"));
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(
        "The file couldn't be uploaded. Try again.",
      );
    });
  });

  describe("endpoint refusals (C6)", () => {
    it.each([
      [
        501,
        "Importing data needs a data source with transactions (a MongoDB replica set). This project's data source has none, so nothing was imported.",
      ],
      [413, "This file is larger than 10 MB. Split it into smaller files."],
      [403, "Data can only be imported from inside a project in the console."],
      [401, "The import couldn't be started. Try again."],
      [400, "The import couldn't be started. Try again."],
      [500, "The import couldn't be started. Try again."],
    ])("shows the %s text inline, keeps the file and does not run", async (status, message) => {
      importData.mockRejectedValue({ status, errors: [] });
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(message);
      expect(screen.queryByTestId("data-import-running")).not.toBeInTheDocument();
      expect(within(dialog()).getByText("Product_sample.json")).toBeInTheDocument();
      expect(primary()).toBeEnabled();
      expect(importData).toHaveBeenCalledWith({
        schemaName: "Product",
        fileId: "f-1",
        messageCoRelationId: expect.stringMatching(/^[0-9a-f-]{36}$/),
      });
      notify(resultOf(correlationId()));
      expect(toastMock.toast).not.toHaveBeenCalled();
    });

    it("shows the network failure text when no answer comes", async () => {
      importData.mockRejectedValue(new TypeError("Failed to fetch"));
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(
        "The import couldn't be started. Try again.",
      );
    });

    it("on a 404 shows SCHEMA_NOT_LIVE when Storage still reads the uploaded file (Q1)", async () => {
      importData.mockRejectedValue({ status: 404, errors: [] });
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(
        "This schema isn't live, so data can't be imported. Publish it first.",
      );
      expect(getFile).toHaveBeenCalledWith({ itemId: "f-1", projectKey: "project-1" });
    });

    it.each([
      ["refuses", () => getFile.mockRejectedValue({ status: 404 })],
      ["answers without the file", () => getFile.mockResolvedValue(null as never)],
    ])("on a 404 shows FILE_NOT_FOUND when Storage %s (Q1)", async (_, arrange) => {
      arrange();
      importData.mockRejectedValue({ status: 404, errors: [] });
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      expect(await within(dialog()).findByRole("alert")).toHaveTextContent(
        "The uploaded file couldn't be found in Storage. Try again.",
      );
    });
  });

  describe("running import and result", () => {
    it("uploads, starts, runs and on success closes, toasts and reloads the current page (H6, H7, H8, H12)", async () => {
      renderTab();
      const user = await startImport();
      expect(presign).toHaveBeenCalledWith(
        expect.objectContaining({
          accessModifier: "Private",
          moduleName: 11,
          configurationName: "Default",
        }),
      );
      expect(screen.getByTestId("data-import-running")).toHaveTextContent(
        "Importing… You can close this dialog. The result appears here and as a message when the import finishes.",
      );
      expect(screen.getByTestId("data-import-running")).toHaveAttribute("aria-live", "polite");
      expect(primary()).toBeDisabled();
      expect(cancel()).toHaveTextContent("Close");

      await user.click(cancel());
      await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
      expect(importButton()).toHaveAttribute("aria-disabled", "true");
      expect(
        document.getElementById(importButton().getAttribute("aria-describedby")!),
      ).toHaveTextContent("An import is running.");

      const queries = executeGraphQL.mock.calls.length;
      notify(resultOf(correlationId()));
      await waitFor(() => expect(executeGraphQL.mock.calls).toHaveLength(queries + 1));
      expect(executeGraphQL.mock.calls.at(-1)![0].query).toBe(
        executeGraphQL.mock.calls[queries - 1][0].query,
      );
      expect(toastTexts()).toEqual(["Success | 2 records imported successfully."]);
      expect(importButton()).not.toHaveAttribute("aria-disabled");
    });

    it("returns focus to the toolbar button when the modal closes while the import runs (C10, C16)", async () => {
      renderTab();
      const user = await startImport();
      await user.click(cancel());
      await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
      expect(importButton()).toHaveAttribute("aria-disabled", "true");
      await waitFor(() => expect(importButton()).toHaveFocus());
      await user.click(importButton());
      expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    });

    it("says 1 record for a single record and offers the imported file from the toast (H11)", async () => {
      renderTab();
      await startImport();
      notify(resultOf(correlationId(), { ImportedCount: 1 }));
      await waitFor(() =>
        expect(toastTexts()).toEqual(["Success | 1 record imported successfully."]),
      );
      await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
      const action = toastMock.toast.mock.calls[0][0].action as ReactElement<{
        onClick: () => void;
        children: string;
      }>;
      expect(action.props.children).toBe("View imported file");
      await act(async () => action.props.onClick());
      await waitFor(() =>
        expect(screen.getByTestId("location")).toHaveTextContent("/p1/storage?directoryId=dir-9"),
      );
      expect(getFile).toHaveBeenCalledWith({ itemId: "f-1", projectKey: "project-1" });
    });

    it("imports a data export of the schema and says how many records already existed", async () => {
      renderTab();
      const exported = {
        format: "blocks.data.schema-data-export",
        formatVersion: 1,
        schemaName: "Product",
        count: 2,
        piiFieldsOmitted: [],
        records: [
          { ItemId: "1", Name: "A" },
          { ItemId: "2", Name: "B" },
        ],
      };
      await startImport(userEvent.setup(), jsonFile(JSON.stringify(exported), "Product_data.json"));
      notify(resultOf(correlationId(), { ImportedCount: 0, SkippedCount: 2 }));
      await waitFor(() =>
        expect(toastTexts()).toEqual([
          "Success | No new records to import. 2 records already existed and were skipped.",
        ]),
      );
    });

    it("ignores another import's notification and unreadable ones (C7, example 5)", async () => {
      renderTab();
      await startImport();
      notify(resultOf("someone-else"));
      act(() => {
        window.dispatchEvent(
          new CustomEvent("data-import", { detail: { message: { denormalizedPayload: "{oops" } } }),
        );
        window.dispatchEvent(new CustomEvent("data-import", { detail: undefined }));
      });
      expect(toastMock.toast).not.toHaveBeenCalled();
      expect(screen.getByTestId("data-import-running")).toBeInTheDocument();
    });

    it("handles the same notification once (C8)", async () => {
      renderTab();
      await startImport();
      const id = correlationId();
      const queries = executeGraphQL.mock.calls.length;
      notify(resultOf(id));
      notify(resultOf(id));
      await waitFor(() => expect(toastMock.toast).toHaveBeenCalledTimes(1));
      expect(executeGraphQL.mock.calls).toHaveLength(queries + 1);
    });

    it("handles a result that arrives before the endpoint's answer", async () => {
      let answer: (value: unknown) => void = () => {};
      importData.mockImplementation(() => new Promise((resolve) => (answer = resolve)));
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      await waitFor(() => expect(importData).toHaveBeenCalled());
      notify(resultOf(correlationId()));
      await act(async () => answer({ isSuccess: true }));
      expect(toastMock.toast).toHaveBeenCalledTimes(1);
      expect(importButton()).not.toHaveAttribute("aria-disabled");
    });

    it("lists 50 validation errors and +N more, toasts the first one, and reopens on the failure view (H9, C10)", async () => {
      renderTab();
      const user = await startImport();
      await user.keyboard("{Escape}");
      await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
      const errors = Array.from({ length: 50 }, (_, i) => ({
        Record: i + 2,
        Field: "Price",
        Message: "The value is not valid.",
        ValidationType: "InvalidValue",
      }));
      notify(
        resultOf(correlationId(), {
          IsSuccess: false,
          ImportedCount: 0,
          ErrorCode: "VALIDATION_FAILED",
          TotalErrorCount: 63,
          Errors: errors,
        }),
      );
      await waitFor(() =>
        expect(toastTexts()).toEqual([
          "Import failed | Record 2 · Price · The value is not valid.",
        ]),
      );
      expect(toastMock.toast.mock.calls[0][0].variant).toBe("destructive");

      await user.click(importButton());
      const failure = await screen.findByTestId("data-import-failure");
      expect(failure.tagName).toBe("OUTPUT");
      expect(failure).toHaveTextContent("63 problems were found. Fix them and import again.");
      expect(
        within(screen.getByTestId("data-import-errors")).getAllByRole("listitem"),
      ).toHaveLength(50);
      expect(within(failure).getByText("+13 more")).toBeInTheDocument();

      await user.click(within(failure).getByRole("button", { name: "View imported file" }));
      await waitFor(() =>
        expect(screen.getByTestId("location")).toHaveTextContent("/p1/storage?directoryId=dir-9"),
      );
    });

    it("shows a deleted file's message and stays on the page (C11)", async () => {
      getFile.mockRejectedValue({ status: 404 });
      renderTab();
      await startImport();
      notify(resultOf(correlationId(), { IsSuccess: false, ErrorCode: "INVALID_FILE" }));
      const failure = await screen.findByTestId("data-import-failure");
      await userEvent.click(within(failure).getByRole("button", { name: "View imported file" }));
      await waitFor(() =>
        expect(toastMock.showErrorToast).toHaveBeenCalledWith({
          errors: "The imported file is no longer in Storage.",
        }),
      );
      expect(screen.getByTestId("location")).toHaveTextContent("/p1/data-gateway/Product");
    });

    it.each([
      [
        "ATOMIC_NOT_SUPPORTED",
        "Importing data needs a data source with transactions (a MongoDB replica set). This project's data source has none, so nothing was imported.",
      ],
      [
        "TRANSACTION_CONFLICT",
        "The import kept conflicting with other changes and was not saved. Try again.",
      ],
      ["SOMETHING_NEW", "The import failed. Nothing was imported."],
    ])(
      "words the job-level code %s in the toast and the failure view (H10, D26)",
      async (code, text) => {
        renderTab();
        await startImport();
        notify(resultOf(correlationId(), { IsSuccess: false, ErrorCode: code }));
        const failure = await screen.findByTestId("data-import-failure");
        expect(failure).toHaveTextContent(`Nothing was imported.${text}`);
        expect(toastTexts()).toEqual([`Import failed | ${text}`]);
        expect(screen.queryByText(/more$/)).not.toBeInTheDocument();
      },
    );

    it("renders markup in error messages and fields as plain text (C9)", async () => {
      renderTab();
      await startImport();
      const markup = "<img src=x onerror=alert(1)><b>bold</b>";
      notify(
        resultOf(correlationId(), {
          IsSuccess: false,
          ErrorCode: "VALIDATION_FAILED",
          TotalErrorCount: 1,
          Errors: [
            { Record: null, Field: "<script>x</script>", Message: markup, ValidationType: null },
          ],
        }),
      );
      const failure = await screen.findByTestId("data-import-failure");
      expect(failure).toHaveTextContent("1 problem was found. Fix it and import again.");
      expect(within(failure).getByRole("listitem")).toHaveTextContent(
        `<script>x</script> · ${markup}`,
      );
      expect(failure.querySelector("img, b, script")).toBeNull();
    });

    it("clears the failure view when a new file is chosen, and a new import can start (C12)", async () => {
      renderTab();
      const user = await startImport();
      notify(resultOf(correlationId(), { IsSuccess: false, ErrorCode: "INVALID_FILE" }));
      await screen.findByTestId("data-import-failure");
      await chooseFile(user, jsonFile(SAMPLE, "fixed.json"));
      expect(screen.queryByTestId("data-import-failure")).not.toBeInTheDocument();
      await user.click(primary());
      await screen.findByTestId("data-import-running");
      expect(importData).toHaveBeenCalledTimes(2);
    });

    it("shows nothing and does not throw when the result arrives after the tab unmounted (C15)", async () => {
      const { unmount } = renderTab();
      await startImport();
      const id = correlationId();
      unmount();
      const queries = executeGraphQL.mock.calls.length;
      expect(() => notify(resultOf(id))).not.toThrow();
      expect(toastMock.toast).not.toHaveBeenCalled();
      expect(executeGraphQL.mock.calls).toHaveLength(queries);
    });
  });

  describe("Cancel (Q2)", () => {
    it("closes the modal and clears the chosen file", async () => {
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(cancel());
      await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
      await user.click(importButton());
      await screen.findByRole("dialog");
      expect(screen.queryByTestId("data-import-chosen-file")).not.toBeInTheDocument();
      expect(primary()).toBeDisabled();
    });

    it("sends no further request after Cancel while the upload is under way", async () => {
      let answer: (value: unknown) => void = () => {};
      presign.mockImplementation(() => new Promise((resolve) => (answer = resolve)));
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      await waitFor(() => expect(presign).toHaveBeenCalled());
      expect(primary()).toHaveTextContent("Uploading…");
      await user.click(cancel());
      await act(async () => answer({ isSuccess: true, fileId: "f-1", uploadUrl: "u" }));
      expect(putFile).not.toHaveBeenCalled();
      expect(importData).not.toHaveBeenCalled();
      expect(importButton()).not.toHaveAttribute("aria-disabled");
    });

    it("still enters the running state when the endpoint call was already sent", async () => {
      let answer: (value: unknown) => void = () => {};
      importData.mockImplementation(() => new Promise((resolve) => (answer = resolve)));
      renderTab();
      const user = await openModal();
      await chooseFile(user, jsonFile(SAMPLE));
      await user.click(primary());
      await waitFor(() => expect(importData).toHaveBeenCalled());
      expect(primary()).toHaveTextContent("Starting import…");
      await user.click(cancel());
      await act(async () => answer({ isSuccess: true }));
      await waitFor(() => expect(importButton()).toHaveAttribute("aria-disabled", "true"));
      notify(resultOf(correlationId()));
      await waitFor(() =>
        expect(toastTexts()).toEqual(["Success | 2 records imported successfully."]),
      );
    });
  });

  it("works with the keyboard alone and returns focus to the toolbar button on close (C16)", async () => {
    renderTab();
    await screen.findByText("Row A");
    const user = userEvent.setup();
    importButton().focus();
    await user.keyboard("{Enter}");
    await screen.findByRole("dialog");
    const dropZone = within(dialog()).getByRole("button", { name: "Choose a JSON file to import" });
    dropZone.focus();
    await user.tab();
    expect(within(dialog()).getByRole("button", { name: "Download sample JSON" })).toHaveFocus();
    await user.tab();
    expect(cancel()).toHaveFocus();
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    expect(importButton()).toHaveFocus();
  });
});
