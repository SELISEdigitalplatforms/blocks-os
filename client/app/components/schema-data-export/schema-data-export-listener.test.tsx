import { StrictMode } from "react";
import { act, render, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useImpersonateStore } from "@seliseblocks/genesis-os";
import { showErrorToast, toast } from "@/hooks/use-toast";
import { storageService } from "@/modules/data/storage/services/storage.service";
import type { IGetFileByFileIDResponse } from "@/modules/data/storage/models/storage.model";
import { SchemaDataExportListener } from "@/components/schema-data-export/schema-data-export-listener";
import { useSchemaDataExportStore } from "@/components/schema-data-export/schema-data-export.store";

vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn(), showErrorToast: vi.fn() }));
vi.mock("@/modules/data/storage/services/storage.service", () => ({
  storageService: { file: { getFilesDownloadUrl: vi.fn() } },
}));

const mockDownloadUrl = vi.mocked(storageService.file.getFilesDownloadUrl);
const mockToast = vi.mocked(toast);
const mockErrorToast = vi.mocked(showErrorToast);

type ImpersonateState = ReturnType<typeof useImpersonateStore.getState>;

/** Switches the token's project as genesis-os does when a project is opened or left. */
const setTokenProject = (tenantId: string | null, overrides: Partial<ImpersonateState> = {}) =>
  act(() => {
    useImpersonateStore.setState({
      isInitialized: true,
      isImpersonated: tenantId !== null,
      impersonatedTenantId: tenantId,
      originalTenantId: "root",
      detachedReason: null,
      ...overrides,
    });
  });

const addPending = (fileId: string, projectKey = "p1", projectName = "Shop") =>
  useSchemaDataExportStore.getState().add({ fileId, projectKey, projectName, schemaName: "Order" });

/** As genesis-os dispatches the `schema-export` built-in notification. */
const notify = (payload: Record<string, unknown>) =>
  act(() => {
    window.dispatchEvent(
      new CustomEvent("schema-export", {
        detail: { message: { denormalizedPayload: JSON.stringify(payload) } },
      }),
    );
  });

const done = (fileId: string, isSuccess = true) =>
  notify({
    IsSuccess: isSuccess,
    FileId: fileId,
    Kind: "schema-data-export",
    ProjectKey: "p1",
    SchemaName: "Order",
  });

const fileResponse = (overrides: Partial<IGetFileByFileIDResponse> = {}) =>
  ({
    isSuccess: true,
    url: "https://files.example/Order_data_20261213120000.json",
    name: "Order_data_20261213120000.json ",
    ...overrides,
  }) as IGetFileByFileIDResponse;

const SUCCESS_TOAST = {
  title: "Status",
  description: "Data export downloaded successfully.",
  variant: "success",
};
const DOWNLOAD_FAILED_TOAST = {
  title: "Download failed",
  description: "Data export download failed. Please try again.",
  variant: "destructive",
};
const readyToast = (project: string) => ({
  title: "Data export ready",
  description: `Your data export from ${project} is ready. It downloads when you open that project again.`,
  variant: "info",
});

let clicks: Array<{ href: string; download: string }> = [];

describe("SchemaDataExportListener", () => {
  beforeEach(() => {
    clicks = [];
    vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      clicks.push({ href: this.href, download: this.download });
    });
    mockDownloadUrl.mockResolvedValue(fileResponse());
    setTokenProject("p1");
  });

  afterEach(() => {
    useSchemaDataExportStore.setState({ pending: {} });
    vi.restoreAllMocks();
    vi.resetAllMocks();
  });

  it("renders nothing", () => {
    const { container } = render(<SchemaDataExportListener />);
    expect(container).toBeEmptyDOMElement();
  });

  it("downloads a finished export of the token's project with that file and project (H4)", async () => {
    render(<SchemaDataExportListener />);
    addPending("f1");
    done("f1");

    await waitFor(() => expect(mockToast).toHaveBeenCalledWith(SUCCESS_TOAST));
    expect(mockDownloadUrl).toHaveBeenCalledWith({ fileId: "f1", projectKey: "p1" });
    expect(clicks).toEqual([
      {
        href: "https://files.example/Order_data_20261213120000.json",
        download: "Order_data_20261213120000.json",
      },
    ]);
    expect(document.querySelector("a[download]")).toBeNull();
    expect(useSchemaDataExportStore.getState().pending).toEqual({});
  });

  it("downloads once for a notification delivered twice (C8)", async () => {
    render(<SchemaDataExportListener />);
    addPending("f1");
    done("f1");
    done("f1");
    await waitFor(() => expect(mockToast).toHaveBeenCalledWith(SUCCESS_TOAST));
    done("f1");

    expect(mockDownloadUrl).toHaveBeenCalledTimes(1);
    expect(clicks).toHaveLength(1);
    expect(mockToast).toHaveBeenCalledTimes(1);
  });

  it("downloads once when the project changes while the download runs (C8)", async () => {
    let resolveUrl: (value: IGetFileByFileIDResponse) => void = () => {};
    mockDownloadUrl.mockReturnValue(new Promise((resolve) => (resolveUrl = resolve)));
    render(<SchemaDataExportListener />);
    addPending("f1");
    done("f1");
    await waitFor(() => expect(mockDownloadUrl).toHaveBeenCalledTimes(1));

    setTokenProject("p2");
    setTokenProject("p1");
    await act(async () => resolveUrl(fileResponse()));

    await waitFor(() => expect(mockToast).toHaveBeenCalledWith(SUCCESS_TOAST));
    expect(mockDownloadUrl).toHaveBeenCalledTimes(1);
    expect(clicks).toHaveLength(1);
  });

  it("ignores a schema export notification and an unknown file id: no toast, no request (C7)", () => {
    render(<SchemaDataExportListener />);
    addPending("f1");
    notify({ IsSuccess: true, FileId: "f1" });
    done("someone-elses-file");

    expect(mockDownloadUrl).not.toHaveBeenCalled();
    expect(mockToast).not.toHaveBeenCalled();
    expect(mockErrorToast).not.toHaveBeenCalled();
    expect(useSchemaDataExportStore.getState().pending.f1).toBeDefined();
  });

  it("ignores a malformed payload without throwing (C12)", () => {
    render(<SchemaDataExportListener />);
    addPending("f1");
    act(() => {
      window.dispatchEvent(
        new CustomEvent("schema-export", { detail: { message: { denormalizedPayload: "{oops" } } }),
      );
    });
    notify({ IsSuccess: true, Kind: "schema-data-export" });

    expect(mockDownloadUrl).not.toHaveBeenCalled();
    expect(mockToast).not.toHaveBeenCalled();
  });

  it("a failed job shows the error toast wherever the user is, removes the entry and requests no file (C5)", () => {
    setTokenProject(null);
    render(<SchemaDataExportListener />);
    addPending("f1");
    done("f1", false);

    expect(mockErrorToast).toHaveBeenCalledWith({
      errors: ["Data export failed. Please try again."],
    });
    expect(mockDownloadUrl).not.toHaveBeenCalled();
    expect(useSchemaDataExportStore.getState().pending).toEqual({});

    setTokenProject("p1");
    expect(mockDownloadUrl).not.toHaveBeenCalled();
  });

  it("shows the download-failed toast and removes the entry when no URL comes back (C6)", async () => {
    mockDownloadUrl.mockResolvedValue(fileResponse({ url: "" }));
    render(<SchemaDataExportListener />);
    addPending("f1");
    done("f1");

    await waitFor(() => expect(mockToast).toHaveBeenCalledWith(DOWNLOAD_FAILED_TOAST));
    expect(clicks).toHaveLength(0);
    expect(useSchemaDataExportStore.getState().pending).toEqual({});
  });

  it("shows the download-failed toast when get-file answers isSuccess false or fails (C6)", async () => {
    mockDownloadUrl.mockImplementation(async ({ fileId }) => {
      if (fileId === "f1") return fileResponse({ isSuccess: false });
      throw new Error("404");
    });
    render(<SchemaDataExportListener />);
    addPending("f1");
    addPending("f2");
    done("f1");
    done("f2");

    await waitFor(() => expect(mockToast).toHaveBeenCalledTimes(2));
    expect(mockToast.mock.calls.map(([options]) => options)).toEqual([
      DOWNLOAD_FAILED_TOAST,
      DOWNLOAD_FAILED_TOAST,
    ]);
    expect(mockDownloadUrl).toHaveBeenCalledTimes(2);
    expect(clicks).toHaveLength(0);
    expect(useSchemaDataExportStore.getState().pending).toEqual({});
  });

  it("keeps the export pending in another project, says so once, and downloads it on return (H6, H7, C9)", async () => {
    render(<SchemaDataExportListener />);
    addPending("f1", "p1", "Shop");
    setTokenProject("p2");
    done("f1");
    done("f1");

    expect(mockToast).toHaveBeenCalledTimes(1);
    expect(mockToast).toHaveBeenCalledWith(readyToast("Shop"));
    expect(mockDownloadUrl).not.toHaveBeenCalled();
    expect(useSchemaDataExportStore.getState().pending.f1.ready).toBe(true);

    setTokenProject("p3");
    expect(mockDownloadUrl).not.toHaveBeenCalled();

    setTokenProject("p1");
    await waitFor(() => expect(mockToast).toHaveBeenLastCalledWith(SUCCESS_TOAST));
    expect(mockDownloadUrl).toHaveBeenCalledExactlyOnceWith({ fileId: "f1", projectKey: "p1" });
    expect(clicks).toHaveLength(1);
    expect(useSchemaDataExportStore.getState().pending).toEqual({});
  });

  it("keeps the export pending outside any project (console overview) (H6)", () => {
    render(<SchemaDataExportListener />);
    addPending("f1", "p1", "Shop");
    setTokenProject(null);
    done("f1");

    expect(mockToast).toHaveBeenCalledWith(readyToast("Shop"));
    expect(mockDownloadUrl).not.toHaveBeenCalled();
  });

  it("requests no file while this window's session is held by another window (C9)", async () => {
    render(<SchemaDataExportListener />);
    addPending("f1");
    setTokenProject("p1", { detachedReason: "another-project" });
    done("f1");

    expect(mockDownloadUrl).not.toHaveBeenCalled();
    expect(mockToast).toHaveBeenCalledWith(readyToast("Shop"));

    setTokenProject("p1");
    await waitFor(() => expect(mockToast).toHaveBeenLastCalledWith(SUCCESS_TOAST));
    expect(mockDownloadUrl).toHaveBeenCalledTimes(1);
  });

  it("treats an uninitialized impersonation state as elsewhere, then downloads once it shows the project (C10)", async () => {
    render(<SchemaDataExportListener />);
    addPending("f1");
    setTokenProject("p1", { isInitialized: false });
    done("f1");

    expect(mockDownloadUrl).not.toHaveBeenCalled();
    expect(useSchemaDataExportStore.getState().pending.f1.ready).toBe(true);

    setTokenProject("p1");
    await waitFor(() => expect(mockToast).toHaveBeenLastCalledWith(SUCCESS_TOAST));
    expect(mockDownloadUrl).toHaveBeenCalledExactlyOnceWith({ fileId: "f1", projectKey: "p1" });
  });

  it("handles two pending exports separately and downloads each once (H8)", async () => {
    mockDownloadUrl.mockImplementation(async ({ fileId }) =>
      fileResponse({ url: `https://files.example/${fileId}.json`, name: `${fileId}.json` }),
    );
    render(<SchemaDataExportListener />);
    addPending("f1", "p1", "Shop");
    addPending("f2", "p2", "Billing");
    done("f2");
    expect(mockToast).toHaveBeenCalledWith(readyToast("Billing"));
    done("f1");
    await waitFor(() => expect(clicks).toHaveLength(1));
    expect(clicks[0].download).toBe("f1.json");

    setTokenProject("p2");
    await waitFor(() => expect(clicks).toHaveLength(2));
    expect(clicks[1].download).toBe("f2.json");
    setTokenProject("p1");
    setTokenProject("p2");
    expect(mockDownloadUrl).toHaveBeenCalledTimes(2);
    expect(useSchemaDataExportStore.getState().pending).toEqual({});
  });

  it("downloads a ready export of the current project when it mounts, and once under StrictMode", async () => {
    addPending("f1");
    useSchemaDataExportStore.getState().markReady("f1");
    render(
      <StrictMode>
        <SchemaDataExportListener />
      </StrictMode>,
    );

    await waitFor(() => expect(mockToast).toHaveBeenCalledWith(SUCCESS_TOAST));
    expect(mockDownloadUrl).toHaveBeenCalledTimes(1);
  });

  it("listens once under StrictMode and stops listening when unmounted", async () => {
    const { unmount } = render(
      <StrictMode>
        <SchemaDataExportListener />
      </StrictMode>,
    );
    addPending("f1");
    setTokenProject("p2");
    done("f1");
    expect(mockToast).toHaveBeenCalledTimes(1);

    unmount();
    setTokenProject("p1");
    addPending("f2");
    done("f2");
    expect(mockDownloadUrl).not.toHaveBeenCalled();
    expect(mockToast).toHaveBeenCalledTimes(1);
  });
});
