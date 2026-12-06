import { act, renderHook, waitFor } from "@testing-library/react";
import { useQuery } from "@tanstack/react-query";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";

import { toast } from "@/hooks/use-toast";
import { createQueryWrapper } from "@/modules/localization/test-utils/query-wrapper";
import {
  dispatchImportNotification,
  exampleImportResult,
  importNotification,
} from "@/modules/localization/test-utils/helpers/import-result";
import {
  getModuleSyncDelay,
  parseLanguageImportNotification,
  useLanguageImportProgress,
} from "./use-language-import-progress";

vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));

describe("useLanguageImportProgress", () => {
  beforeEach(() => vi.clearAllMocks());
  afterEach(() => vi.useRealTimers());

  it("tracks an import until the matching notification, then completes after one list refresh", async () => {
    const refetch = vi.fn().mockResolvedValue({ data: { totalCount: 250 } });
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(() => useLanguageImportProgress({ totalCount: 0, refetch }), {
      wrapper,
    });

    act(() => {
      result.current.onImportStarted({
        correlationId: "correlation-1",
        fileName: "large-import.csv",
      });
    });

    expect(result.current.progress).toEqual(
      expect.objectContaining({
        status: "processing",
        fileNames: ["large-import.csv"],
      }),
    );

    act(() => {
      window.dispatchEvent(
        new CustomEvent("language-import-export", {
          detail: {
            payload: { responseKey: "correlation-1" },
            DenormalizedPayload: { IsSuccess: true },
          },
        }),
      );
    });

    await waitFor(() => expect(result.current.progress).toBeNull());
    expect(refetch).toHaveBeenCalledTimes(1);
    expect(toast).toHaveBeenCalledWith(expect.objectContaining({ title: "Import complete" }));
  });

  it("ignores notifications for a different import", () => {
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(() => useLanguageImportProgress({ totalCount: 0 }), {
      wrapper,
    });

    act(() => {
      result.current.onImportStarted({
        correlationId: "correlation-1",
        fileName: "large-import.csv",
      });
      window.dispatchEvent(
        new CustomEvent("language-import-export", {
          detail: {
            payload: { responseKey: "another-import" },
            DenormalizedPayload: { IsSuccess: true },
          },
        }),
      );
    });

    expect(result.current.progress?.status).toBe("processing");
  });

  it("keeps refetching modules after import until modules referenced by imported keys appear", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const refetch = vi.fn().mockResolvedValue({
      data: { totalCount: 2, keys: [{ moduleId: "existing" }, { moduleId: "imported" }] },
    });
    // The imported module only becomes readable after the keys do.
    let isImportedModuleReadable = false;
    const fetchModules = vi.fn(async () =>
      isImportedModuleReadable
        ? [{ itemId: "existing" }, { itemId: "imported" }]
        : [{ itemId: "existing" }],
    );
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(
      () => {
        const modules = useQuery({
          queryKey: localizationQueryKeys.modules.list("tenant-1"),
          queryFn: fetchModules,
        });
        return { modules, importProgress: useLanguageImportProgress({ totalCount: 0, refetch }) };
      },
      { wrapper },
    );

    await waitFor(() => expect(result.current.modules.data).toHaveLength(1));

    act(() => {
      result.current.importProgress.onImportStarted({
        correlationId: "correlation-1",
        fileName: "modules.csv",
      });
    });

    act(() => {
      window.dispatchEvent(
        new CustomEvent("language-import-export", {
          detail: {
            payload: { responseKey: "correlation-1" },
            DenormalizedPayload: { IsSuccess: true },
          },
        }),
      );
    });

    await waitFor(() => expect(result.current.importProgress.progress).toBeNull());
    expect(result.current.modules.data).toHaveLength(1);
    isImportedModuleReadable = true;

    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000);
    });

    await waitFor(() => expect(result.current.modules.data).toHaveLength(2));
    const callsAfterSync = fetchModules.mock.calls.length;

    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000);
    });
    expect(fetchModules).toHaveBeenCalledTimes(callsAfterSync);
  });

  it("backs off module sync delays and caps them at 15 seconds", () => {
    expect([0, 1, 2, 3, 11].map(getModuleSyncDelay)).toEqual([2000, 4000, 8000, 15000, 15000]);
  });

  it("keeps syncing modules for longer than 30 seconds and reports while it is syncing", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const refetch = vi.fn().mockResolvedValue({
      data: { totalCount: 1, keys: [{ moduleId: "imported" }] },
    });
    let isImportedModuleReadable = false;
    const fetchModules = vi.fn(async () =>
      isImportedModuleReadable ? [{ itemId: "imported" }] : [],
    );
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(
      () => {
        const modules = useQuery({
          queryKey: localizationQueryKeys.modules.list("tenant-1"),
          queryFn: fetchModules,
        });
        return { modules, importProgress: useLanguageImportProgress({ totalCount: 0, refetch }) };
      },
      { wrapper },
    );

    await waitFor(() => expect(result.current.modules.isSuccess).toBe(true));

    act(() => {
      result.current.importProgress.onImportStarted({
        correlationId: "correlation-1",
        fileName: "slow.csv",
      });
    });

    act(() => {
      window.dispatchEvent(
        new CustomEvent("language-import-export", {
          detail: {
            payload: { responseKey: "correlation-1" },
            DenormalizedPayload: { IsSuccess: true },
          },
        }),
      );
    });

    await waitFor(() => expect(result.current.importProgress.progress).toBeNull());
    await waitFor(() => expect(result.current.importProgress.isSyncingModules).toBe(true));

    await act(async () => {
      await vi.advanceTimersByTimeAsync(60_000);
    });
    expect(result.current.importProgress.isSyncingModules).toBe(true);
    isImportedModuleReadable = true;

    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000);
    });

    await waitFor(() => expect(result.current.modules.data).toHaveLength(1));
    await waitFor(() => expect(result.current.importProgress.isSyncingModules).toBe(false));
  });

  describe("SPEC11: bounded completion polling", () => {
    const succeed = (correlationId = "correlation-1") =>
      act(() => {
        window.dispatchEvent(
          new CustomEvent("language-import-export", {
            detail: {
              payload: { responseKey: correlationId },
              DenormalizedPayload: { IsSuccess: true },
            },
          }),
        );
      });
    const fail = (correlationId = "correlation-1") =>
      act(() => {
        window.dispatchEvent(
          new CustomEvent("language-import-export", {
            detail: {
              payload: { responseKey: correlationId },
              DenormalizedPayload: { IsSuccess: false },
            },
          }),
        );
      });

    const setup = (baseline: number, probeTotalCount = vi.fn().mockResolvedValue(baseline)) => {
      const refetch = vi.fn().mockResolvedValue({ data: { totalCount: baseline, keys: [] } });
      const { wrapper, queryClient } = createQueryWrapper();
      const invalidate = vi.spyOn(queryClient, "invalidateQueries");
      const view = renderHook(
        () => useLanguageImportProgress({ totalCount: baseline, refetch, probeTotalCount }),
        { wrapper },
      );
      act(() => {
        view.result.current.onImportStarted({
          correlationId: "correlation-1",
          fileName: "keys.csv",
        });
      });
      return { ...view, refetch, probeTotalCount, invalidate };
    };

    const advance = (ms: number) =>
      act(async () => {
        await vi.advanceTimersByTimeAsync(ms);
      });

    it("completes on the notification when no key was added (H10, H12)", async () => {
      vi.useFakeTimers();
      const { result, refetch, probeTotalCount, invalidate } = setup(120);

      succeed();
      await advance(0);

      expect(result.current.progress).toBeNull();
      expect(refetch).toHaveBeenCalledTimes(1);
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ title: "Import complete" }));
      expect(invalidate).toHaveBeenCalledWith({
        queryKey: localizationQueryKeys.languageKeys.all,
        refetchType: "none",
      });
      expect(invalidate).toHaveBeenCalledWith({ queryKey: localizationQueryKeys.modules.all });
      expect(invalidate).toHaveBeenCalledWith({ queryKey: localizationQueryKeys.languages.all });
      expect(invalidate).toHaveBeenCalledWith({
        queryKey: localizationQueryKeys.languageKeys.duplicateSummaryPrefix,
      });

      // Nothing more over the next 6 minutes (example 4).
      await advance(6 * 60_000);
      expect(refetch).toHaveBeenCalledTimes(1);
      expect(probeTotalCount).not.toHaveBeenCalled();
    });

    it("probes the count with one request per poll and refetches the list only at completion (H11, C17)", async () => {
      vi.useFakeTimers();
      const probe = vi.fn().mockResolvedValue(10);
      const { result, refetch } = setup(10, probe);

      await advance(14_999);
      expect(probe).not.toHaveBeenCalled();
      await advance(1);
      expect(probe).toHaveBeenCalledTimes(1);
      await advance(5_000 * 3);
      expect(probe).toHaveBeenCalledTimes(4);
      expect(refetch).not.toHaveBeenCalled();

      probe.mockResolvedValue(11);
      await advance(5_000);
      expect(probe).toHaveBeenCalledTimes(5);
      expect(refetch).toHaveBeenCalledTimes(1);
      expect(result.current.progress).toBeNull();

      await advance(60_000);
      expect(probe).toHaveBeenCalledTimes(5);
    });

    it("re-renders do not restart or add probes", async () => {
      vi.useFakeTimers();
      const { rerender, probeTotalCount } = setup(10);
      for (let elapsed = 0; elapsed < 30_000; elapsed += 500) {
        rerender();
        await advance(500);
      }
      // 15 s, 20 s, 25 s, 30 s.
      expect(probeTotalCount).toHaveBeenCalledTimes(4);
    });

    it("stops probing at 60 attempts and stays delayed (C14)", async () => {
      vi.useFakeTimers();
      const { result, probeTotalCount, refetch } = setup(10);

      await advance(15_000 + 59 * 5_000);
      expect(probeTotalCount).toHaveBeenCalledTimes(60);
      expect(result.current.progress?.status).toBe("delayed");

      await advance(5 * 60_000);
      expect(probeTotalCount).toHaveBeenCalledTimes(60);
      expect(refetch).not.toHaveBeenCalled();
    });

    it("completes a delayed import when its notification arrives (C15)", async () => {
      vi.useFakeTimers();
      const { result, refetch } = setup(10);
      await advance(15_000 + 59 * 5_000);
      expect(result.current.progress?.status).toBe("delayed");

      succeed();
      await advance(0);

      expect(result.current.progress).toBeNull();
      expect(refetch).toHaveBeenCalledTimes(1);
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ title: "Import complete" }));
    });

    it("sets failed, shows the failure toast and sends no probe (C16)", async () => {
      vi.useFakeTimers();
      const { result, probeTotalCount, refetch } = setup(10);

      fail();
      await advance(10 * 60_000);

      expect(result.current.progress?.status).toBe("failed");
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" }));
      expect(probeTotalCount).not.toHaveBeenCalled();
      expect(refetch).not.toHaveBeenCalled();
    });

    const notify = (detail: unknown) =>
      act(() => {
        window.dispatchEvent(new CustomEvent("language-import-export", { detail }));
      });

    it("ignores a notification when no import is pending", async () => {
      vi.useFakeTimers();
      const refetch = vi.fn();
      const { wrapper } = createQueryWrapper();
      const { result } = renderHook(
        () => useLanguageImportProgress({ totalCount: 0, refetch, probeTotalCount: vi.fn() }),
        { wrapper },
      );

      succeed();
      await advance(0);

      expect(result.current.progress).toBeNull();
      expect(refetch).not.toHaveBeenCalled();
      expect(toast).not.toHaveBeenCalled();
    });

    it("matches a notification without a correlation id to the only pending import", async () => {
      vi.useFakeTimers();
      const { result, refetch } = setup(10);

      notify({ DenormalizedPayload: { IsSuccess: true } });
      await advance(0);

      expect(result.current.progress).toBeNull();
      expect(refetch).toHaveBeenCalledTimes(1);
    });

    it("keeps processing until every import of a batch has its notification", async () => {
      vi.useFakeTimers();
      const { result, refetch } = setup(10);
      act(() => {
        result.current.onImportStarted({ correlationId: "correlation-2", fileName: "more.csv" });
      });

      // Without a correlation id it cannot tell which of the two finished.
      notify({ DenormalizedPayload: { IsSuccess: true } });
      await advance(0);
      expect(result.current.progress?.pendingCorrelationIds).toEqual([
        "correlation-1",
        "correlation-2",
      ]);

      succeed("correlation-1");
      await advance(0);
      expect(result.current.progress?.status).toBe("processing");
      expect(result.current.progress?.pendingCorrelationIds).toEqual(["correlation-2"]);
      expect(refetch).not.toHaveBeenCalled();

      succeed("correlation-2");
      await advance(0);
      expect(result.current.progress).toBeNull();
      expect(refetch).toHaveBeenCalledTimes(1);
    });

    it("sends nothing after unmount (C18)", async () => {
      vi.useFakeTimers();
      const { unmount, probeTotalCount } = setup(10);
      unmount();
      await advance(10 * 60_000);
      expect(probeTotalCount).not.toHaveBeenCalled();
    });
  });

  it("ends an import on its notification even when no key was added (SPEC21 H9)", async () => {
    // An update-only import: the key count never grows.
    const refetch = vi.fn().mockResolvedValue({ data: { totalCount: 10 } });
    const { wrapper, queryClient } = createQueryWrapper();
    const invalidate = vi.spyOn(queryClient, "invalidateQueries");
    const { result } = renderHook(() => useLanguageImportProgress({ totalCount: 10, refetch }), {
      wrapper,
    });

    act(() => {
      result.current.onImportStarted({ correlationId: "c1", fileName: "update.xlsx" });
    });
    act(() =>
      dispatchImportNotification(
        importNotification("c1", true, exampleImportResult({ created: 0 })),
      ),
    );

    await waitFor(() => expect(result.current.progress).toBeNull());
    expect(refetch).toHaveBeenCalledTimes(1);
    expect(toast).toHaveBeenCalledWith(expect.objectContaining({ title: "Import complete" }));
    expect(invalidate).toHaveBeenCalledWith({ queryKey: localizationQueryKeys.modules.all });
  });

  it("marks the import failed on a failed notification from the worker (SPEC21 C8)", async () => {
    const refetch = vi.fn().mockResolvedValue({ data: { totalCount: 0 } });
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(() => useLanguageImportProgress({ totalCount: 0, refetch }), {
      wrapper,
    });

    act(() => {
      result.current.onImportStarted({ correlationId: "c1", fileName: "keys.json" });
    });
    act(() =>
      dispatchImportNotification(
        importNotification("c2", false, exampleImportResult({ errorCode: "INVALID_FILE" })),
      ),
    );
    expect(result.current.progress?.status).toBe("processing");

    act(() =>
      dispatchImportNotification(
        importNotification("c1", false, exampleImportResult({ errorCode: "PARTIALLY_APPLIED" })),
      ),
    );
    expect(result.current.progress?.status).toBe("failed");
    expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" }));
  });

  it("reads the correlation id, outcome and result of the server's import notification", () => {
    expect(parseLanguageImportNotification(importNotification("c1", true))).toEqual({
      correlationId: "c1",
      isSuccess: true,
      fileId: "file-1",
      result: exampleImportResult(),
    });
    // Wrapped in `message`, in PascalCase, as some hubs deliver it.
    expect(
      parseLanguageImportNotification({
        message: JSON.stringify({
          Payload: { ResponseKey: "c9" },
          DenormalizedPayload: {
            Message: { IsSuccess: "false", Result: { Created: 2, ErrorCode: "FILE_CHANGED" } },
          },
        }),
      }),
    ).toEqual({
      correlationId: "c9",
      isSuccess: false,
      fileId: undefined,
      result: {
        created: 2,
        updated: 0,
        unchanged: 0,
        skipped: 0,
        newModules: 0,
        skippedLanguages: [],
        errorCode: "FILE_CHANGED",
      },
    });
  });
});
