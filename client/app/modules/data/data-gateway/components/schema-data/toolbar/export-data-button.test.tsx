import type { ReactElement } from "react";
import { act, render as rtlRender, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useImpersonateStore, useProjectStore } from "@seliseblocks/genesis-os";
import { showErrorToast, toast } from "@/hooks/use-toast";
import { useSchemaDataExportStore } from "@/components/schema-data-export";
import { ExportDataButton } from "@/modules/data/data-gateway/components/schema-data/toolbar/export-data-button";

// The real useSchemaDataExport mutation runs; only the service call is replaced.
const exportSchemaData = vi.hoisted(() => vi.fn());
vi.mock("@/modules/data/data-gateway/services/configuration.service", () => ({
  configurationService: { exportSchemaData },
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn(), showErrorToast: vi.fn() }));

const mockToast = vi.mocked(toast);
const mockErrorToast = vi.mocked(showErrorToast);
const FAILED = { errors: ["Data export failed. Please try again."] };
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

type ProjectState = ReturnType<typeof useProjectStore.getState>;

const accepted = (itemId = "file-1") => ({ isSuccess: true, data: { acknowledged: true, itemId } });
const button = () => screen.getByRole("button", { name: "Export data" });
const render = (ui: ReactElement) =>
  rtlRender(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { mutations: { retry: false } } })}
    >
      {ui}
    </QueryClientProvider>,
  );

describe("ExportDataButton", () => {
  beforeEach(() => {
    exportSchemaData.mockResolvedValue(accepted());
    useImpersonateStore.setState({
      isInitialized: true,
      isImpersonated: true,
      impersonatedTenantId: "p1",
      originalTenantId: "root",
      detachedReason: null,
    });
    useProjectStore.setState({
      selectedProject: { tenantId: "p1", name: "Shop" } as ProjectState["selectedProject"],
    });
  });

  afterEach(() => {
    useSchemaDataExportStore.setState({ pending: {} });
    vi.clearAllMocks();
  });

  it("is an icon button named and titled Export data, with the Refresh button's classes (H1, H10)", () => {
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    expect(button()).toBeEnabled();
    expect(button()).toHaveAttribute("title", "Export data");
    expect(button()).toHaveClass("h-8", "w-8");
    expect(button().querySelector("svg")).toHaveClass("h-4", "w-4");
  });

  it("does not submit a surrounding form: the Data tab renders inside the schema structure form", async () => {
    const onSubmit = vi.fn((event: { preventDefault: () => void }) => event.preventDefault());
    render(
      <form onSubmit={onSubmit}>
        <ExportDataButton schemaName="Order" disabled={false} />
      </form>,
    );
    expect(button()).toHaveAttribute("type", "button");
    await userEvent.click(button());
    await waitFor(() => expect(exportSchemaData).toHaveBeenCalledTimes(1));
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it("is disabled when the tab has nothing to export, and sends nothing (C1)", async () => {
    render(<ExportDataButton schemaName="Order" disabled />);
    expect(button()).toBeDisabled();
    await userEvent.click(button());
    expect(exportSchemaData).not.toHaveBeenCalled();
  });

  it("posts only the schema name and a correlation id (H2)", async () => {
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    await userEvent.click(button());

    expect(exportSchemaData).toHaveBeenCalledTimes(1);
    const payload = exportSchemaData.mock.calls[0][0];
    expect(Object.keys(payload).sort()).toEqual(["messageCoRelationId", "schemaName"]);
    expect(payload.schemaName).toBe("Order");
    expect(payload.messageCoRelationId).toMatch(UUID);
  });

  it("on success shows the start toast and adds the pending entry with the token's project and its name (H3)", async () => {
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    await userEvent.click(button());

    expect(mockToast).toHaveBeenCalledWith({
      title: "Export in progress",
      description: "Download begins automatically when your export is ready.",
      variant: "info",
    });
    expect(useSchemaDataExportStore.getState().pending).toEqual({
      "file-1": {
        fileId: "file-1",
        projectKey: "p1",
        projectName: "Shop",
        schemaName: "Order",
        ready: false,
        downloading: false,
      },
    });
  });

  it("stays usable for another export after the request returns (H9)", async () => {
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    await userEvent.click(button());
    exportSchemaData.mockResolvedValue(accepted("file-2"));
    await userEvent.click(button());

    expect(button()).toBeEnabled();
    expect(exportSchemaData).toHaveBeenCalledTimes(2);
    expect(Object.keys(useSchemaDataExportStore.getState().pending)).toEqual(["file-1", "file-2"]);
  });

  it("starts the export from the keyboard with Enter or Space (H11)", async () => {
    const user = userEvent.setup();
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    await user.tab();
    expect(button()).toHaveFocus();
    await user.keyboard("{Enter}");
    await user.keyboard(" ");
    expect(exportSchemaData).toHaveBeenCalledTimes(2);
  });

  it("sends one request for a double click and is disabled while the request is in flight (C2)", async () => {
    let resolve: (value: unknown) => void = () => {};
    exportSchemaData.mockReturnValue(new Promise((r) => (resolve = r)));
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    await userEvent.dblClick(button());
    expect(exportSchemaData).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(button()).toBeDisabled());

    await act(async () => resolve(accepted()));
    await waitFor(() => expect(button()).toBeEnabled());
    expect(exportSchemaData).toHaveBeenCalledTimes(1);
    expect(useSchemaDataExportStore.getState().pending["file-1"]).toBeDefined();
  });

  it.each([
    [
      "a rejected request (403, 400, 404, 5xx, network)",
      () => exportSchemaData.mockRejectedValue(new Error("403")),
    ],
    ["isSuccess false", () => exportSchemaData.mockResolvedValue({ isSuccess: false, data: null })],
    [
      "no itemId (C4)",
      () => exportSchemaData.mockResolvedValue({ isSuccess: true, data: { acknowledged: true } }),
    ],
    ["no response body", () => exportSchemaData.mockResolvedValue(undefined)],
  ])("on %s shows the failure toast and adds nothing pending (C3)", async (_label, arrange) => {
    arrange();
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    await userEvent.click(button());

    expect(mockErrorToast).toHaveBeenCalledWith(FAILED);
    expect(mockToast).not.toHaveBeenCalled();
    expect(useSchemaDataExportStore.getState().pending).toEqual({});
    expect(button()).toBeEnabled();
  });

  it("sends nothing and shows the failure toast while the token's project is unknown", async () => {
    useImpersonateStore.setState({ isInitialized: false });
    render(<ExportDataButton schemaName="Order" disabled={false} />);
    await userEvent.click(button());

    expect(exportSchemaData).not.toHaveBeenCalled();
    expect(mockErrorToast).toHaveBeenCalledWith(FAILED);
  });
});
