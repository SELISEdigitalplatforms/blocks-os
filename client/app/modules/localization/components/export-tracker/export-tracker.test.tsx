import { act, render } from "@testing-library/react";
import { QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router";
import type { ReactElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { makeTestQueryClient } from "@/modules/localization/test-utils/render";
import { toast } from "@/hooks/use-toast";
import { storageService } from "@blocks-storage/services/storage.service";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import {
  AUTO_DOWNLOAD_WINDOW_MS,
  ExportTracker,
  RECONCILE_INTERVAL_MS,
  STALE_AFTER_MS,
  extractExportResult,
  resetExportTrackerMemory,
} from "./export-tracker";
import { useExportTrackerStore } from "./use-export-tracker-store";

let tenantId = "t1";
const navigate = vi.fn();

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId } }),
  useScopedPath: () => (path: string) => `/app/p1/${path}`,
}));
vi.mock("react-router", async (original) => ({
  ...(await original<typeof import("react-router")>()),
  useNavigate: () => navigate,
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@blocks-storage/services/storage.service", () => ({
  storageService: { file: { getFilesDownloadUrl: vi.fn() } },
}));
vi.mock("@/modules/localization/services/language-manager.service", () => ({
  languageManagerService: { getUilmExport: vi.fn() },
}));

const getUrl = vi.mocked(storageService.file.getFilesDownloadUrl);
const getExport = vi.mocked(languageManagerService.getUilmExport);
const mockToast = vi.mocked(toast);

const NOW = new Date("2026-12-02T10:00:00Z").getTime();

const track = (fileId: string, startedAgoMs = 0, tenant = "t1") =>
  useExportTrackerStore.getState().add(tenant, {
    fileId,
    fileName: `uilm_csv_${fileId}.csv`,
    correlationId: `corr-${fileId}`,
    startedAt: NOW - startedAgoMs,
  });

/** A notification as genesis-os dispatches it: the correlation as responseKey, the result in DenormalizedPayload. */
const notify = (message: Record<string, unknown>, responseKey?: string) =>
  act(async () => {
    window.dispatchEvent(
      new CustomEvent("language-import-export", {
        detail: {
          payload: { responseKey },
          DenormalizedPayload: JSON.stringify({ Message: message }),
        },
      }),
    );
    await Promise.resolve();
    await Promise.resolve();
  });

const flush = () =>
  act(async () => {
    for (let i = 0; i < 6; i++) await Promise.resolve();
  });

const renderTracker = () => {
  const client = makeTestQueryClient();
  const invalidate = vi.spyOn(client, "invalidateQueries");
  const view = render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <ExportTracker />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return { ...view, invalidate };
};

const clicks: string[] = [];

describe("export-tracker/export-tracker", () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ["setInterval", "clearInterval", "Date"] });
    vi.setSystemTime(NOW);
    vi.clearAllMocks();
    tenantId = "t1";
    clicks.length = 0;
    sessionStorage.clear();
    useExportTrackerStore.setState({ byTenant: {} });
    resetExportTrackerMemory();
    getUrl.mockResolvedValue({ url: "https://storage/signed", name: "x" } as never);
    vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      clicks.push(this.download);
    });
    Object.defineProperty(document, "visibilityState", { value: "visible", configurable: true });
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it("H6: a matching success downloads once and offers Download again", async () => {
    track("A");
    const { invalidate } = renderTracker();

    await notify({ IsSuccess: true, FileId: "A", Status: "Ready", KeyCount: 240 }, "corr-A");
    await flush();

    expect(getUrl).toHaveBeenCalledWith({ fileId: "A", projectKey: "t1" });
    expect(clicks).toEqual(["uilm_csv_A.csv"]);
    const call = mockToast.mock.calls[0][0];
    expect(call.title).toBe("Export downloaded");
    expect(call.description).toBe("uilm_csv_A.csv (240 keys)");
    expect((call.action as ReactElement<{ children: string }>).props.children).toBe(
      "Download again",
    );
    expect(useExportTrackerStore.getState().listFor("t1")).toEqual([]);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["export-history"] });
  });

  it("H8: two tracked exports are each handled when their own result arrives", async () => {
    track("A");
    track("B");
    renderTracker();

    await notify({ IsSuccess: true, FileId: "B" });
    await flush();
    expect(clicks).toEqual(["uilm_csv_B.csv"]);
    expect(
      useExportTrackerStore
        .getState()
        .listFor("t1")
        .map((e) => e.fileId),
    ).toEqual(["A"]);

    // Matched by correlation only.
    await notify({ IsSuccess: true }, "corr-A");
    await flush();
    expect(clicks).toEqual(["uilm_csv_B.csv", "uilm_csv_A.csv"]);
  });

  it("C7: a notification that matches nothing is ignored", async () => {
    track("A");
    renderTracker();

    await notify({ IsSuccess: true, FileId: "other" }, "import-correlation");
    await flush();

    expect(getUrl).not.toHaveBeenCalled();
    expect(mockToast).not.toHaveBeenCalled();
  });

  it("C8: the same result twice downloads and toasts once", async () => {
    track("A");
    renderTracker();

    await notify({ IsSuccess: true, FileId: "A" });
    await notify({ IsSuccess: true, FileId: "A" });
    await flush();

    expect(clicks).toHaveLength(1);
    expect(mockToast).toHaveBeenCalledTimes(1);
  });

  it("C6: a failure shows the server's reason and an Export History action, never 'check the logs'", async () => {
    track("A");
    renderTracker();

    await notify({
      IsSuccess: false,
      FileId: "A",
      Status: "Failed",
      ErrorCode: "XLSX_CELL_TOO_LONG",
      ErrorMessage: "Key common/LEGAL_TEXT is too long.",
    });
    await flush();

    const call = mockToast.mock.calls[0][0];
    expect(call.title).toBe("Export failed");
    expect(call.description).toBe("Key common/LEGAL_TEXT is too long.");
    expect(call.variant).toBe("destructive");
    expect(JSON.stringify(call)).not.toMatch(/check the logs/i);
    (call.action as ReactElement<{ onClick: () => void }>).props.onClick();
    expect(navigate).toHaveBeenCalledWith("/app/p1/services/language/export-history");
    expect(getUrl).not.toHaveBeenCalled();
  });

  it("C6: a failure without a message uses the mapped text of its code", async () => {
    track("A");
    renderTracker();

    await notify({ IsSuccess: false, FileId: "A", ErrorCode: "UPLOAD_FAILED" });
    await flush();

    expect(mockToast.mock.calls[0][0].description).toBe(
      "The file could not be saved to storage. Try again.",
    );
  });

  it("C9: when the download URL cannot be had, the toast offers a Download retry", async () => {
    track("A");
    getUrl.mockRejectedValueOnce(new Error("storage down"));
    renderTracker();

    await notify({ IsSuccess: true, FileId: "A" });
    await flush();

    const call = mockToast.mock.calls[0][0];
    expect(call.title).toBe("Export ready, but the download could not start.");
    const action = call.action as ReactElement<{ children: string; onClick: () => void }>;
    expect(action.props.children).toBe("Download");
    action.props.onClick();
    await flush();
    expect(clicks).toEqual(["uilm_csv_A.csv"]);
  });

  it("H9, D3: a result found later than 10 minutes after the start is offered, not downloaded", async () => {
    track("A", AUTO_DOWNLOAD_WINDOW_MS + 60_000);
    getExport.mockResolvedValue({
      fileId: "A",
      fileName: "uilm_csv_A.csv",
      status: "Ready",
    } as never);

    renderTracker();
    await flush();

    expect(getExport).toHaveBeenCalledWith("A");
    expect(clicks).toEqual([]);
    expect(mockToast.mock.calls[0][0].title).toBe("Export ready");
  });

  it("H9: on mount a missed failure is found with GetUilmExport", async () => {
    track("A", 60_000);
    getExport.mockResolvedValue({
      fileId: "A",
      fileName: "uilm_csv_A.csv",
      status: "Failed",
      errorCode: "EXPORT_TIMED_OUT",
    } as never);

    renderTracker();
    await flush();

    expect(mockToast.mock.calls[0][0].description).toBe(
      "The export did not finish within 60 minutes.",
    );
  });

  it("C11: no requests while nothing is tracked, and at most one per export every 15 s", async () => {
    renderTracker();
    await act(async () => vi.advanceTimersByTime(RECONCILE_INTERVAL_MS * 3));
    expect(getExport).not.toHaveBeenCalled();
  });

  it("C11: an export is checked once per interval and not before it is 15 s old", async () => {
    getExport.mockResolvedValue({ fileId: "A", status: "InProgress" } as never);
    track("A");
    renderTracker();
    await flush();
    expect(getExport).not.toHaveBeenCalled();

    for (let tick = 1; tick <= 3; tick++) {
      await act(async () => vi.advanceTimersByTime(RECONCILE_INTERVAL_MS));
      await flush();
    }
    expect(getExport).toHaveBeenCalledTimes(3);
  });

  it("C11: nothing is checked while the tab is hidden", async () => {
    Object.defineProperty(document, "visibilityState", { value: "hidden", configurable: true });
    track("A", 60_000);
    renderTracker();
    await act(async () => vi.advanceTimersByTime(RECONCILE_INTERVAL_MS * 2));
    await flush();
    expect(getExport).not.toHaveBeenCalled();
  });

  it("C10: a 404 drops the export quietly; a network error keeps it for the next tick", async () => {
    track("A", 60_000);
    track("B", 60_000);
    getExport.mockImplementation(async (fileId: string) => {
      throw fileId === "A"
        ? { status: 404, errors: { FileId: "NOT_FOUND" } }
        : { status: 500, errors: { general: "Failed to fetch" } };
    });

    renderTracker();
    await flush();

    expect(
      useExportTrackerStore
        .getState()
        .listFor("t1")
        .map((e) => e.fileId),
    ).toEqual(["B"]);
    expect(mockToast).not.toHaveBeenCalled();
  });

  it("an export still running an hour after its start is checked once more, then dropped", async () => {
    track("A", STALE_AFTER_MS + 1);
    getExport.mockResolvedValue({ fileId: "A", status: "InProgress" } as never);

    renderTracker();
    await flush();

    expect(getExport).toHaveBeenCalledTimes(1);
    expect(useExportTrackerStore.getState().listFor("t1")).toEqual([]);
  });

  it("C14: only the current project's exports are handled and checked", async () => {
    track("OTHER", 60_000, "t2");
    renderTracker();

    await notify({ IsSuccess: true, FileId: "OTHER" });
    await flush();

    expect(getUrl).not.toHaveBeenCalled();
    expect(getExport).not.toHaveBeenCalled();
    expect(useExportTrackerStore.getState().listFor("t2")).toHaveLength(1);
  });

  it("reads the result from every payload shape genesis-os has delivered", () => {
    expect(
      extractExportResult({
        message: {
          payload: { ResponseKey: "c1" },
          denormalizedPayload:
            '{"Message":{"IsSuccess":"false","FileId":"F","ErrorCode":"UPLOAD_FAILED"}}',
        },
      }),
    ).toMatchObject({
      correlationId: "c1",
      fileId: "F",
      isSuccess: false,
      errorCode: "UPLOAD_FAILED",
    });
    expect(
      extractExportResult({
        responseKey: "c2",
        denormalizedPayload: { Message: { IsSuccess: true, KeyCount: 3 } },
      }),
    ).toMatchObject({
      correlationId: "c2",
      isSuccess: true,
      keyCount: 3,
    });
    expect(extractExportResult("not json").isSuccess).toBeUndefined();
  });
});
