import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { SchemaExportOption } from "@/modules/data/data-gateway/models/data-service";
import { SchemaExportOption as IdpSchemaExportOption } from "@/cross-modules/idp/data-access/gateway/models/data-service";

const exportMutateAsync = vi.fn();

vi.mock("@/modules/data/data-gateway/hooks/use-configuration", () => ({
  useSchemaExport: () => ({
    mutateAsync: exportMutateAsync,
    isPending: false,
  }),
}));

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));

let notificationHandler:
  | ((data: unknown) => void | Promise<void>)
  | undefined;
vi.mock("@/modules/data/hooks/use-notification-listener", () => ({
  useNotificationListener: (_event: string, handler: typeof notificationHandler) => {
    notificationHandler = handler;
  },
}));

const toast = vi.fn();
const showErrorToast = vi.fn();
vi.mock("@/hooks/use-toast", () => ({
  toast: (...args: unknown[]) => toast(...args),
  showErrorToast: (...args: unknown[]) => showErrorToast(...args),
}));

const getSchemaList = vi.fn();
vi.mock("@/modules/data/data-gateway/services/configuration.service", () => ({
  configurationService: { getSchemaList: (...a: unknown[]) => getSchemaList(...a) },
}));

const getFilesDownloadUrl = vi.fn();
vi.mock("@/modules/data/storage/services/storage.service", () => ({
  storageService: { file: { getFilesDownloadUrl: (...a: unknown[]) => getFilesDownloadUrl(...a) } },
}));

import ExportSchemaModal from "@/modules/data/data-gateway/components/export-schema/export-schema-modal";

const notification = (fileId: unknown) => ({
  message: { denormalizedPayload: JSON.stringify({ Message: { FileId: fileId } }) },
});

function renderModal(onClose = vi.fn()) {
  const Wrapper = createWrapper();
  const ui = (open: boolean) => (
    <Wrapper>
      <Dialog open={open} onOpenChange={vi.fn()}>
        <ExportSchemaModal onClose={onClose} />
      </Dialog>
    </Wrapper>
  );
  const { rerender } = render(ui(true));
  return { onClose, setOpen: (open: boolean) => rerender(ui(open)) };
}

const schemaItem = (schemaName: string, fields: unknown[] = []) => ({ id: `id-${schemaName}`, schemaName, fields });

function serveSchemas(items: ReturnType<typeof schemaItem>[]) {
  getSchemaList.mockResolvedValue({ isSuccess: true, data: { items, totalCount: items.length } });
}

type User = ReturnType<typeof userEvent.setup>;
const clickNext = (user: User) => user.click(screen.getByRole("button", { name: "Next" }));
const clickSelectFileType = (user: User) => user.click(screen.getByRole("button", { name: "Select file type" }));
const clickExport = (user: User) => user.click(screen.getByRole("button", { name: "Export" }));
/** Defaults through all three steps: Next, Select file type, Export. */
async function exportWithDefaults(user: User) {
  await clickNext(user);
  await clickSelectFileType(user);
  await clickExport(user);
}

describe("ExportSchemaModal", () => {
  beforeEach(() => {
    exportMutateAsync.mockReset();
    toast.mockReset();
    showErrorToast.mockReset();
    getFilesDownloadUrl.mockReset();
    getSchemaList.mockReset();
    notificationHandler = undefined;
  });

  it("opens on the Schemas step with All schemas selected and no list request (H1, C5)", async () => {
    renderModal();
    expect(screen.getByText("Export Schema")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Schemas" })).toBeInTheDocument();
    expect(screen.getByLabelText("All schemas")).toBeChecked();
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
    await new Promise((r) => setTimeout(r, 0));
    expect(getSchemaList).not.toHaveBeenCalled();
  });

  it("shows Schema, Access Policies, Validation Rules and Indexes all ticked on the Include step (H2)", async () => {
    const user = userEvent.setup();
    renderModal();
    await clickNext(user);

    expect(screen.getByRole("heading", { name: "Include" })).toHaveFocus();
    const schema = document.getElementById("export-opt-schema");
    expect(schema).toBeChecked();
    expect(schema).toBeDisabled();
    for (const id of ["export-opt-accessPolicies", "export-opt-validationRules", "export-opt-indexes"]) {
      expect(document.getElementById(id)).toBeChecked();
    }
    expect(screen.getByText("Indexes")).toBeInTheDocument();
    expect(screen.getByLabelText("Select all")).toBeChecked();
  });

  it("walks the three steps forward and back, focusing each heading (C11)", async () => {
    const user = userEvent.setup();
    renderModal();

    await clickNext(user);
    await clickSelectFileType(user);
    expect(screen.getByRole("heading", { name: "File type" })).toHaveFocus();
    expect(screen.getByText("JSON")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Export" })).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Back" }));
    expect(screen.getByRole("heading", { name: "Include" })).toHaveFocus();
    await user.click(screen.getByRole("button", { name: "Back" }));
    expect(screen.getByRole("heading", { name: "Schemas" })).toHaveFocus();
    expect(screen.getByRole("button", { name: "Next" })).toBeInTheDocument();
  });

  it("exports with the defaults as All (7) without schemaNames and closes (H3)", async () => {
    const user = userEvent.setup();
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "file-1" } });
    const { onClose } = renderModal();

    await exportWithDefaults(user);

    expect(exportMutateAsync).toHaveBeenCalledTimes(1);
    const payload = exportMutateAsync.mock.calls[0][0];
    expect(payload).toEqual(
      expect.objectContaining({ projectKey: "t1", exportOption: SchemaExportOption.All }),
    );
    expect(payload.exportOption).toBe(7);
    expect(payload).not.toHaveProperty("schemaNames");
    expect(onClose).toHaveBeenCalled();
  });

  it.each([
    [["Indexes", "Validation Rules"], 1],
    [["Access Policies"], 6],
    [["Access Policies", "Validation Rules"], 4],
    [["Access Policies", "Validation Rules", "Indexes"], 0],
  ])("sends the OR of the ticked flags after unticking %j (H8)", async (untick, expected) => {
    const user = userEvent.setup();
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "f" } });
    renderModal();

    await clickNext(user);
    for (const label of untick) await user.click(screen.getByText(label));
    await clickSelectFileType(user);
    await clickExport(user);

    expect(exportMutateAsync).toHaveBeenCalledWith(expect.objectContaining({ exportOption: expected }));
  });

  it("toggles the three optional sections via the select-all checkbox", async () => {
    const user = userEvent.setup();
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "f" } });
    renderModal();

    await clickNext(user);
    await user.click(screen.getByLabelText("Select all"));
    expect(document.getElementById("export-opt-indexes")).not.toBeChecked();
    await user.click(screen.getByText("Indexes"));
    expect(screen.getByLabelText("Select all")).toHaveAttribute("data-state", "indeterminate");
    await user.click(screen.getByLabelText("Select all"));
    await clickSelectFileType(user);
    await clickExport(user);
    expect(exportMutateAsync).toHaveBeenCalledWith(
      expect.objectContaining({ exportOption: SchemaExportOption.All }),
    );
  });

  it("sends exactly the ticked schema names, sorted, with Selected schemas (H5)", async () => {
    const user = userEvent.setup();
    serveSchemas([
      schemaItem("Customer"),
      schemaItem("Order", [{ name: "customer", type: "Customer", isArray: false }]),
      schemaItem("Product"),
    ]);
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "f" } });
    renderModal();

    await user.click(screen.getByLabelText("Selected schemas"));
    await user.click(await screen.findByLabelText("Order"));
    expect(screen.getByRole("status")).toHaveTextContent("Order references Customer");
    // The warning does not block (C9).
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
    await user.click(screen.getByRole("button", { name: "Add referenced schemas" }));
    expect(screen.queryByText("Order references Customer")).not.toBeInTheDocument();

    await exportWithDefaults(user);
    expect(exportMutateAsync).toHaveBeenCalledWith(
      expect.objectContaining({ exportOption: 7, schemaNames: ["Customer", "Order"] }),
    );
  });

  it("disables Next while Selected schemas has none ticked (C1)", async () => {
    const user = userEvent.setup();
    serveSchemas([schemaItem("Order")]);
    renderModal();

    await user.click(screen.getByLabelText("Selected schemas"));
    expect(screen.getByRole("button", { name: "Next" })).toBeDisabled();
    await user.click(await screen.findByLabelText("Order"));
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
    await user.click(screen.getByLabelText("Order"));
    expect(screen.getByRole("button", { name: "Next" })).toBeDisabled();
  });

  it("keeps Next disabled when the list fails until a schema is ticked (C2)", async () => {
    const user = userEvent.setup();
    getSchemaList.mockRejectedValueOnce(new Error("down"));
    renderModal();

    await user.click(screen.getByLabelText("Selected schemas"));
    expect(await screen.findByText("Couldn't load the schemas.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Next" })).toBeDisabled();
    expect(showErrorToast).not.toHaveBeenCalled();

    serveSchemas([schemaItem("Order")]);
    await user.click(screen.getByRole("button", { name: "Retry" }));
    await user.click(await screen.findByLabelText("Order"));
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
  });

  it("sends no schemaNames after switching from Selected back to All (C7)", async () => {
    const user = userEvent.setup();
    serveSchemas([schemaItem("Order")]);
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "f" } });
    renderModal();

    await user.click(screen.getByLabelText("Selected schemas"));
    await user.click(await screen.findByLabelText("Order"));
    await user.click(screen.getByLabelText("All schemas"));
    await exportWithDefaults(user);

    expect(exportMutateAsync.mock.calls[0][0]).not.toHaveProperty("schemaNames");
  });

  it("shows the defaults again when reopened after an export (H9)", async () => {
    const user = userEvent.setup();
    serveSchemas([schemaItem("Order")]);
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "f" } });
    const { setOpen } = renderModal();

    await user.click(screen.getByLabelText("Selected schemas"));
    await user.click(await screen.findByLabelText("Order"));
    await clickNext(user);
    await user.click(screen.getByText("Indexes"));
    await clickSelectFileType(user);
    await clickExport(user);

    setOpen(false);
    setOpen(true);
    expect(screen.getByLabelText("All schemas")).toBeChecked();
    await clickNext(user);
    for (const id of ["export-opt-accessPolicies", "export-opt-validationRules", "export-opt-indexes"]) {
      expect(document.getElementById(id)).toBeChecked();
    }
    await clickSelectFileType(user);
    expect(screen.getByLabelText("Download")).toBeChecked();
    expect(screen.getByRole("button", { name: "Export" })).toBeEnabled();
  });

  it("starts from the defaults when reopened after Cancel (H1)", async () => {
    const user = userEvent.setup();
    serveSchemas([schemaItem("Order")]);
    const { setOpen } = renderModal();

    await user.click(screen.getByLabelText("Selected schemas"));
    await user.click(await screen.findByLabelText("Order"));
    await clickNext(user);
    await user.click(screen.getByText("Indexes"));

    setOpen(false);
    setOpen(true);
    expect(screen.getByRole("heading", { name: "Schemas" })).toBeInTheDocument();
    expect(screen.getByLabelText("All schemas")).toBeChecked();
    await user.click(screen.getByLabelText("Selected schemas"));
    expect(await screen.findByLabelText("Order")).not.toBeChecked();
    await user.click(screen.getByLabelText("All schemas"));
    await clickNext(user);
    expect(document.getElementById("export-opt-indexes")).toBeChecked();
  });

  it("can be operated with the keyboard alone (C11)", async () => {
    const user = userEvent.setup();
    serveSchemas([schemaItem("Order")]);
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "f" } });
    renderModal();

    const selected = screen.getByLabelText("Selected schemas");
    selected.focus();
    await user.keyboard(" ");
    expect(selected).toBeChecked();
    const order = await screen.findByLabelText("Order");
    order.focus();
    await user.keyboard(" ");
    expect(order).toBeChecked();
    const next = screen.getByRole("button", { name: "Next" });
    next.focus();
    await user.keyboard("{Enter}");
    expect(screen.getByRole("heading", { name: "Include" })).toHaveFocus();

    await user.tab();
    expect(screen.getByLabelText("Select all")).toHaveFocus();
    await user.keyboard(" ");
    expect(document.getElementById("export-opt-indexes")).not.toBeChecked();
    await user.keyboard(" ");

    screen.getByRole("button", { name: "Select file type" }).focus();
    await user.keyboard("{Enter}");
    screen.getByRole("button", { name: "Export" }).focus();
    await user.keyboard("{Enter}");
    expect(exportMutateAsync).toHaveBeenCalledWith(
      expect.objectContaining({ exportOption: 7, schemaNames: ["Order"] }),
    );
  });

  it("loads the list again in a new session after the modal reopens", async () => {
    const user = userEvent.setup();
    serveSchemas([schemaItem("Order")]);
    const { setOpen } = renderModal();

    await user.click(screen.getByLabelText("Selected schemas"));
    await screen.findByLabelText("Order");
    expect(getSchemaList).toHaveBeenCalledTimes(1);

    setOpen(false);
    setOpen(true);
    // The new session opens on All schemas (no request) and loads again once Selected is chosen.
    expect(getSchemaList).toHaveBeenCalledTimes(1);
    await user.click(screen.getByLabelText("Selected schemas"));
    await screen.findByLabelText("Order");
    await waitFor(() => expect(getSchemaList).toHaveBeenCalledTimes(2));
  });

  it("surfaces an error toast and keeps the step when the export request is not successful (C6)", async () => {
    const user = userEvent.setup();
    exportMutateAsync.mockResolvedValue({ isSuccess: false, message: "nope" });
    const { onClose } = renderModal();

    await exportWithDefaults(user);

    expect(showErrorToast).toHaveBeenCalledWith({ errors: ["nope"] });
    expect(onClose).not.toHaveBeenCalled();
    expect(screen.getByRole("button", { name: "Export" })).toBeInTheDocument();
  });

  it("errors when the export succeeds but returns no file id (C6)", async () => {
    const user = userEvent.setup();
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: {} });
    renderModal();

    await exportWithDefaults(user);
    expect(showErrorToast).toHaveBeenCalledWith({
      errors: ["Export succeeded but no file ID was returned."],
    });
  });

  it("downloads the exported file when its completion notification arrives (H11)", async () => {
    const user = userEvent.setup();
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "file-1" } });
    getFilesDownloadUrl.mockResolvedValue({
      isSuccess: true,
      url: "https://example.com/f.json",
      name: "export.json",
    });
    const clickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, "click")
      .mockImplementation(() => {});
    renderModal();

    await exportWithDefaults(user);

    await notificationHandler?.(notification("file-1"));
    expect(getFilesDownloadUrl).toHaveBeenCalledWith({
      fileId: "file-1",
      projectKey: "t1",
    });
    expect(clickSpy).toHaveBeenCalled();
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({ variant: "success" }),
    );
    clickSpy.mockRestore();
  });

  it("shows a destructive toast when the download lookup fails", async () => {
    const user = userEvent.setup();
    exportMutateAsync.mockResolvedValue({ isSuccess: true, data: { itemId: "file-9" } });
    getFilesDownloadUrl.mockRejectedValue(new Error("boom"));
    renderModal();

    await exportWithDefaults(user);

    await notificationHandler?.(notification("file-9"));
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({ variant: "destructive" }),
    );
  });

  it("ignores notifications for file ids it is not tracking", async () => {
    renderModal();
    await notificationHandler?.(notification("unknown-id"));
    expect(getFilesDownloadUrl).not.toHaveBeenCalled();
  });
});

describe("SchemaExportOption", () => {
  it("has the same flags in both copies, with Indexes 4 and All 7 (H10)", () => {
    const expected = { Schema: 0, AccessPolicies: 1, ValidationRules: 2, Indexes: 4, All: 7 };
    expect(SchemaExportOption).toEqual(expected);
    expect(IdpSchemaExportOption).toEqual(expected);
  });
});
