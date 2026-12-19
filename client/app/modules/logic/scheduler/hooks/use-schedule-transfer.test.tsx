import type { ReactNode } from "react";
import { act, renderHook } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";

const svc = vi.hoisted(() => ({
  startExport: vi.fn(),
  imports: { upload: vi.fn(), preview: vi.fn(), apply: vi.fn() },
}));
const imp = svc.imports;
vi.mock("@/modules/logic/scheduler/services/schedule.service", () => ({ scheduleService: svc }));

const toast = vi.hoisted(() => vi.fn());
vi.mock("@/hooks/use-toast", () => ({ toast }));

import {
  useScheduleExport,
  useScheduleImport,
} from "@/modules/logic/scheduler/hooks/use-schedule-transfer";

/** A refused request as the HTTP client throws it: the `{ code, values }` body under `errors`. */
const refused = (code: string, values?: Record<string, unknown>) => ({ errors: { code, values } });

const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider
    client={new QueryClient({ defaultOptions: { mutations: { retry: false } } })}
  >
    {children}
  </QueryClientProvider>
);

const lastToast = () => toast.mock.calls.at(-1)?.[0] as Record<string, unknown>;

beforeEach(() => vi.clearAllMocks());

describe("useScheduleExport", () => {
  it("H1/H2: starts the export and says Export started", async () => {
    svc.startExport.mockResolvedValue({ jobId: "e1", status: "Queued" });
    const { result } = renderHook(() => useScheduleExport(), { wrapper });

    let ok = false;
    await act(async () => {
      ok = await result.current.startExport({ itemIds: ["a", "b"] });
    });

    expect(ok).toBe(true);
    expect(svc.startExport.mock.calls[0][0]).toEqual({ itemIds: ["a", "b"] });
    expect(lastToast()).toEqual({
      variant: "success",
      title: "Export started. You will get a notification when the file is ready.",
    });
  });

  it("is exporting while the request runs", async () => {
    let finish: (value: unknown) => void = () => {};
    svc.startExport.mockReturnValue(new Promise((resolve) => (finish = resolve)));
    const { result } = renderHook(() => useScheduleExport(), { wrapper });

    let running: Promise<boolean> = Promise.resolve(false);
    act(() => {
      running = result.current.startExport({ all: true });
    });
    await vi.waitFor(() => expect(result.current.isExporting).toBe(true));
    await act(async () => {
      finish({ jobId: "e1", status: "Queued" });
      await running;
    });
    await vi.waitFor(() => expect(result.current.isExporting).toBe(false));
  });

  it("C7/C8: words a refused export by its code and returns false", async () => {
    const { result } = renderHook(() => useScheduleExport(), { wrapper });

    svc.startExport.mockRejectedValueOnce(refused("SCHEDULE_NOT_FOUND", { itemIds: ["x"] }));
    let ok = true;
    await act(async () => {
      ok = await result.current.startExport({ itemIds: ["x"] });
    });
    expect(ok).toBe(false);
    expect(lastToast()).toMatchObject({
      variant: "destructive",
      title: "The export could not be started",
      description: "Some selected schedules were not found. Refresh the list and try again.",
    });

    svc.startExport.mockRejectedValueOnce(refused("EXPORT_NO_ITEMS"));
    await act(async () => {
      await result.current.startExport({ all: true });
    });
    expect(lastToast().description).toBe("There is nothing to export.");

    svc.startExport.mockRejectedValueOnce(new Error("offline"));
    await act(async () => {
      await result.current.startExport({ all: true });
    });
    expect(lastToast()).toMatchObject({ title: "The export could not be started" });
    expect(lastToast().description).toBeUndefined();
  });
});

describe("useScheduleImport", () => {
  it("puts the file in storage, then previews the stored file", async () => {
    imp.upload.mockResolvedValue({ fileId: "f1", fileVersionId: "v1" });
    imp.preview.mockResolvedValue({ fileId: "f1", contentHash: "h1", rows: [], secrets: {} });
    const { result } = renderHook(() => useScheduleImport(), { wrapper });
    const file = new File(["{}"], "a.json");

    await act(async () => {
      const stored = await result.current.read.mutateAsync(file);
      await result.current.preview.mutateAsync(stored);
    });

    expect(imp.upload.mock.calls[0][0]).toBe(file);
    expect(imp.preview.mock.calls[0][0]).toEqual({ fileId: "f1", fileVersionId: "v1" });
  });

  it("H8: a queued apply says Import started", async () => {
    imp.apply.mockResolvedValue({ jobId: "i9", status: "Queued" });
    const { result } = renderHook(() => useScheduleImport(), { wrapper });

    await act(async () => {
      await result.current.apply.mutateAsync({
        fileId: "f1",
        contentHash: "h1",
        rows: [{ key: "0", action: "create" }],
      });
    });

    expect(lastToast()).toEqual({ variant: "success", title: "Import started" });
  });

  it("a refused apply shows no toast and rejects, so the dialog keeps its state", async () => {
    imp.apply.mockRejectedValue(refused("INVALID_CHOICES"));
    const { result } = renderHook(() => useScheduleImport(), { wrapper });

    await act(async () => {
      await expect(
        result.current.apply.mutateAsync({
          fileId: "f1",
          contentHash: "h1",
          rows: [],
        }),
      ).rejects.toBeTruthy();
    });
    expect(toast).not.toHaveBeenCalled();
  });
});
