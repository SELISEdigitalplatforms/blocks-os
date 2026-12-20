import { act, render, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { toast } from "@/hooks/use-toast";
import { storageService } from "@/cross-modules/storage/services/storage.service";
import type { IGetFileByFileIDResponse } from "@/cross-modules/storage/models/storage.model";
import {
  DataTransferProvider,
  readTransferNotification,
} from "@/components/data-transfer/data-transfer-provider";

const projectState = {
  selectedProject: { tenantId: "p1", name: "Shop" } as { tenantId: string; name: string } | null,
  projects: [
    { tenantId: "p1", name: "Shop" },
    { tenantId: "p2", name: "Billing" },
  ],
};

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: Object.assign(() => projectState, { getState: () => projectState }),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/cross-modules/storage/services/storage.service", () => ({
  storageService: { file: { getFilesDownloadUrl: vi.fn() } },
}));

const mockInvalidate = vi.fn();
vi.mock("@tanstack/react-query", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@tanstack/react-query")>()),
  useQueryClient: () => ({ invalidateQueries: mockInvalidate }),
}));

const mockDownloadUrl = vi.mocked(storageService.file.getFilesDownloadUrl);

const mockToast = vi.mocked(toast);

const lastToast = () => mockToast.mock.calls.at(-1)?.[0];

/** As genesis-os dispatches a built-in payload notification. */
const notify = (name: string, payload: Record<string, unknown>) =>
  act(() => {
    window.dispatchEvent(
      new CustomEvent(name, {
        detail: { message: { denormalizedPayload: JSON.stringify(payload) } },
      }),
    );
  });

const payload = (overrides: Record<string, unknown> = {}) => ({
  jobId: "j1",
  projectKey: "p1",
  area: "scheduler",
  kind: "export",
  status: "Ready",
  reasonCode: null,
  ...overrides,
});

describe("DataTransferProvider", () => {
  beforeEach(() => {
    projectState.selectedProject = { tenantId: "p1", name: "Shop" };
  });

  afterEach(() => vi.clearAllMocks());

  it("export Ready: success toast naming the area, with no action", () => {
    render(<DataTransferProvider />);
    notify("export-finished", payload());
    expect(lastToast()).toEqual({
      title: "Your export is ready",
      description: "Scheduler",
      variant: "success",
    });
  });

  it("export Failed: error toast with the reason text", () => {
    render(<DataTransferProvider />);
    notify("export-finished", payload({ status: "Failed", reasonCode: "INTERNAL_ERROR" }));
    expect(lastToast()).toEqual({
      title: "Your export failed",
      description: "Something went wrong while the job ran. Try again.",
      variant: "destructive",
    });
  });

  it("import Done: success toast naming the area, with no action", () => {
    render(<DataTransferProvider />);
    notify(
      "import-finished",
      payload({ jobId: "i9", area: "workflow", kind: "import", status: "Done" }),
    );
    expect(lastToast()).toEqual({
      title: "Your import finished",
      description: "Workflow",
      variant: "success",
    });
  });

  it.each([
    ["workflow", ["workflows"]],
    ["scheduler", ["schedules"]],
  ])("import Done in the open project reloads the %s list", (area, queryKey) => {
    render(<DataTransferProvider />);
    notify("import-finished", payload({ area, kind: "import", status: "Done" }));
    expect(mockInvalidate).toHaveBeenCalledWith({ queryKey });
  });

  it("no list reload for a failed import, another project's import, or an export", () => {
    render(<DataTransferProvider />);
    notify("import-finished", payload({ area: "workflow", kind: "import", status: "Failed" }));
    notify(
      "import-finished",
      payload({ area: "workflow", kind: "import", status: "Done", projectKey: "p2" }),
    );
    mockDownloadUrl.mockResolvedValue(null as unknown as IGetFileByFileIDResponse);
    notify("export-finished", payload({ area: "workflow" }));
    expect(mockInvalidate).not.toHaveBeenCalled();
  });

  it("import Failed: error toast with the reason text", () => {
    render(<DataTransferProvider />);
    notify(
      "import-finished",
      payload({ kind: "import", area: "workflow", status: "Failed", reasonCode: "QUEUE_FAILED" }),
    );
    expect(lastToast()).toEqual({
      title: "Your import failed",
      description: "The job could not be started. Try again.",
      variant: "destructive",
    });
  });

  it("another project: the toast names the project", () => {
    render(<DataTransferProvider />);
    notify("export-finished", payload({ projectKey: "p2" }));
    expect(lastToast()).toEqual({
      title: "Your export is ready",
      description: "Scheduler In project Billing.",
      variant: "success",
    });
  });

  it("export Ready with a file: downloads it from storage", async () => {
    mockDownloadUrl.mockResolvedValue({
      url: "https://files.test/s.json",
      name: "s.json",
    } as IGetFileByFileIDResponse);
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});
    render(<DataTransferProvider />);
    notify("export-finished", payload({ fileId: "f1" }));
    await waitFor(() => expect(click).toHaveBeenCalledTimes(1));
    expect(mockDownloadUrl).toHaveBeenCalledWith({ fileId: "f1", projectKey: "p1" });
    const anchor = click.mock.contexts[0] as HTMLAnchorElement;
    expect(anchor.href).toBe("https://files.test/s.json");
    expect(anchor.download).toBe("s.json");
    click.mockRestore();
  });

  it("export Ready but the download URL fails: error toast", async () => {
    mockDownloadUrl.mockRejectedValue(new Error("boom"));
    render(<DataTransferProvider />);
    notify("export-finished", payload({ fileId: "f1" }));
    await waitFor(() =>
      expect(lastToast()).toEqual({
        title: "The export file could not be downloaded",
        description: "Export it again to get a new file.",
        variant: "destructive",
      }),
    );
  });

  it("no download for another project, a failed export or an import", () => {
    render(<DataTransferProvider />);
    notify("export-finished", payload({ fileId: "f1", projectKey: "p2" }));
    notify(
      "export-finished",
      payload({ fileId: null, status: "Failed", reasonCode: "STORAGE_FAILED" }),
    );
    notify("import-finished", payload({ kind: "import", status: "Done", fileId: "f1" }));
    expect(mockDownloadUrl).not.toHaveBeenCalled();
  });

  it("a repeated notification of the same job downloads and toasts once", async () => {
    mockDownloadUrl.mockResolvedValue({
      url: "https://files.test/s.json",
      name: "s.json",
    } as IGetFileByFileIDResponse);
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});
    render(<DataTransferProvider />);
    for (let i = 0; i < 3; i++) notify("export-finished", payload({ fileId: "f1" }));
    await waitFor(() => expect(click).toHaveBeenCalledTimes(1));
    expect(mockDownloadUrl).toHaveBeenCalledTimes(1);
    expect(mockToast).toHaveBeenCalledTimes(1);

    notify("export-finished", payload({ jobId: "j2", fileId: "f2" }));
    await waitFor(() => expect(click).toHaveBeenCalledTimes(2));
    click.mockRestore();
  });

  it("ignores events that are not a transfer payload", () => {
    render(<DataTransferProvider />);
    notify("export-finished", { foo: "bar" });
    notify("export-finished", payload({ area: "proxy" }));
    expect(mockToast).not.toHaveBeenCalled();
  });
});

describe("readTransferNotification", () => {
  const expected = {
    jobId: "j1",
    projectKey: "p1",
    area: "scheduler",
    kind: "export",
    status: "Ready",
    reasonCode: null,
    fileId: null,
  };

  it("reads a flat payload, a top-level denormalizedPayload and PascalCase keys", () => {
    expect(readTransferNotification(payload())).toEqual(expected);
    expect(readTransferNotification({ DenormalizedPayload: payload() })).toEqual(expected);
    expect(
      readTransferNotification({
        message: {
          denormalizedPayload: JSON.stringify({
            JobId: "j1",
            ProjectKey: "p1",
            Area: "scheduler",
            Kind: "export",
            Status: "Ready",
            ReasonCode: null,
          }),
        },
      }),
    ).toEqual(expected);
  });

  it("returns null for anything else", () => {
    expect(readTransferNotification(null)).toBeNull();
    expect(readTransferNotification("not json")).toBeNull();
    expect(readTransferNotification(payload({ kind: "other" }))).toBeNull();
  });
});
