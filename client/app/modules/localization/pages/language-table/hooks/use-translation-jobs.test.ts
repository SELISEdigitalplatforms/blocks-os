import { act, renderHook } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { toast } from "@/hooks/use-toast";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import {
  KEY_TRANSLATION_POLL_INTERVAL_MS,
  KEY_TRANSLATION_POLL_MAX_ATTEMPTS,
} from "@/modules/localization/hooks/use-language-manager";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import { createQueryWrapper } from "@/modules/localization/test-utils/query-wrapper";
import {
  BULK_TRANSLATION_MARKER_MS,
  getTranslateEventKind,
  TRANSLATION_JOB_EVENT_WINDOW_MS,
  useTranslationJobs,
} from "./use-translation-jobs";

vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/services/language-manager.service", () => ({
  languageManagerService: { fetchBlocksLanguageKeyById: vi.fn() },
}));

const svc = vi.mocked(languageManagerService);
const BASE = "2026-11-23T10:00:00Z";
const LATER = "2026-11-23T10:00:08Z";

const keyAt = (itemId: string, lastUpdateDate: string, defaultValue = "Hello") =>
  ({
    itemId,
    lastUpdateDate,
    resources: [
      { culture: "en-US", value: defaultValue },
      { culture: "de-DE", value: "" },
    ],
  }) as never;

const translateEvent = (responseKey?: string) =>
  act(() => {
    window.dispatchEvent(
      new CustomEvent("translate-all", {
        detail: {
          ...(responseKey ? { payload: { responseKey } } : {}),
          DenormalizedPayload: { IsSuccess: true },
        },
      }),
    );
  });

const advance = (ms: number) =>
  act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });

const setup = () => {
  const { wrapper, queryClient } = createQueryWrapper();
  const reset = vi.spyOn(queryClient, "resetQueries").mockResolvedValue();
  const invalidate = vi.spyOn(queryClient, "invalidateQueries");
  const onAllViewReset = vi.fn();
  const view = renderHook(
    () => useTranslationJobs({ tenantId: "t1", defaultLanguageCode: "en-US", onAllViewReset }),
    { wrapper },
  );
  const allViewResets = () =>
    reset.mock.calls.filter(
      ([filters]) => filters?.queryKey === localizationQueryKeys.languageKeys.infinitePrefix,
    ).length;
  const detailInvalidations = () =>
    invalidate.mock.calls.filter(
      ([filters]) => filters?.queryKey === localizationQueryKeys.languageKeys.detailPrefix,
    ).length;
  return {
    ...view,
    queryClient,
    reset,
    invalidate,
    onAllViewReset,
    allViewResets,
    detailInvalidations,
  };
};

/** Starts a single-key job the way the table does: baseline, request accepted, register. */
const startAcceptedKeyJob = async (result: ReturnType<typeof setup>["result"], keyId: string) => {
  let register: () => void = () => {};
  await act(async () => {
    register = await result.current.startKeyJob(keyId);
  });
  act(() => register());
};

describe("useTranslationJobs", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.useFakeTimers();
  });
  afterEach(() => vi.useRealTimers());

  it("reads the ResponseKey tolerantly", () => {
    expect(getTranslateEventKind({ payload: { responseKey: "Translate All" } })).toBe("all");
    expect(getTranslateEventKind({ Payload: { ResponseKey: "Translate Key" } })).toBe("keys");
    expect(getTranslateEventKind({ ResponseKey: "Translate Key" })).toBe("keys");
    expect(
      getTranslateEventKind({
        message: JSON.stringify({ payload: { responseKey: "Translate All" } }),
      }),
    ).toBe("all");
    expect(getTranslateEventKind({})).toBe("any");
    expect(getTranslateEventKind({ payload: { responseKey: "Other" } })).toBe("any");
    expect(getTranslateEventKind("{not json")).toBe("any");
    expect(getTranslateEventKind({ message: "null" })).toBe("any");
    expect(getTranslateEventKind(42)).toBe("any");
  });

  describe("single-key jobs", () => {
    it("marks the key once registered and clears it when that key is done (H6)", async () => {
      svc.fetchBlocksLanguageKeyById
        .mockResolvedValueOnce(keyAt("k1", BASE)) // baseline
        .mockResolvedValueOnce(keyAt("k1", BASE))
        .mockResolvedValueOnce(keyAt("k1", LATER));
      const { result } = setup();

      await startAcceptedKeyJob(result, "k1");
      expect(result.current.translatingKeys.has("k1")).toBe(true);

      await advance(KEY_TRANSLATION_POLL_INTERVAL_MS);
      expect(result.current.translatingKeys.has("k1")).toBe(true);
      await advance(KEY_TRANSLATION_POLL_INTERVAL_MS);
      expect(result.current.translatingKeys.has("k1")).toBe(false);
      // Baseline plus two polls (example 3 has one more unchanged poll).
      expect(svc.fetchBlocksLanguageKeyById).toHaveBeenCalledTimes(3);
    });

    it("tracks two keys separately (H7)", async () => {
      svc.fetchBlocksLanguageKeyById.mockImplementation(async ({ itemId }) => keyAt(itemId, BASE));
      const { result } = setup();

      await startAcceptedKeyJob(result, "a");
      await advance(1_000);
      await startAcceptedKeyJob(result, "b");
      expect([...result.current.translatingKeys].sort()).toEqual(["a", "b"]);

      svc.fetchBlocksLanguageKeyById.mockImplementation(async ({ itemId }) =>
        keyAt(itemId, itemId === "a" ? LATER : BASE),
      );
      await advance(KEY_TRANSLATION_POLL_INTERVAL_MS);
      expect([...result.current.translatingKeys]).toEqual(["b"]);
    });

    it("registers nothing for a key without default-language text (C20)", async () => {
      svc.fetchBlocksLanguageKeyById.mockResolvedValue(keyAt("k1", BASE, ""));
      const { result } = setup();

      await startAcceptedKeyJob(result, "k1");
      await advance(KEY_TRANSLATION_POLL_INTERVAL_MS * 3);

      expect(result.current.translatingKeys.size).toBe(0);
      expect(svc.fetchBlocksLanguageKeyById).toHaveBeenCalledTimes(1);
    });

    it("registers nothing when the request is refused, since register is never called (C11)", async () => {
      svc.fetchBlocksLanguageKeyById.mockResolvedValue(keyAt("k1", BASE));
      const { result } = setup();

      await act(async () => {
        await result.current.startKeyJob("k1");
      });
      await advance(KEY_TRANSLATION_POLL_INTERVAL_MS * 3);

      expect(result.current.translatingKeys.size).toBe(0);
      expect(svc.fetchBlocksLanguageKeyById).toHaveBeenCalledTimes(1);
    });

    it("removes the label and shows the info toast at the cap (C8)", async () => {
      svc.fetchBlocksLanguageKeyById.mockResolvedValue(keyAt("k3", BASE));
      const { result } = setup();
      await startAcceptedKeyJob(result, "k3");

      await advance(KEY_TRANSLATION_POLL_INTERVAL_MS * KEY_TRANSLATION_POLL_MAX_ATTEMPTS);

      expect(result.current.translatingKeys.has("k3")).toBe(false);
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "info",
          description:
            "Translation is taking longer than expected. The new values will appear when it finishes.",
        }),
      );
      await advance(KEY_TRANSLATION_POLL_INTERVAL_MS * 5);
      expect(svc.fetchBlocksLanguageKeyById).toHaveBeenCalledTimes(
        1 + KEY_TRANSLATION_POLL_MAX_ATTEMPTS,
      );
    });

    it("checks each pending key once on a Translate Key event (C9)", async () => {
      svc.fetchBlocksLanguageKeyById.mockImplementation(async ({ itemId }) => keyAt(itemId, BASE));
      const { result } = setup();
      await startAcceptedKeyJob(result, "a");
      await startAcceptedKeyJob(result, "b");
      const before = svc.fetchBlocksLanguageKeyById.mock.calls.length;

      svc.fetchBlocksLanguageKeyById.mockImplementation(async ({ itemId }) =>
        keyAt(itemId, itemId === "a" ? LATER : BASE),
      );
      translateEvent("Translate Key");
      await advance(0);

      expect(svc.fetchBlocksLanguageKeyById.mock.calls).toHaveLength(before + 2);
      expect([...result.current.translatingKeys]).toEqual(["b"]);
    });
  });

  describe("bulk and Translate All jobs", () => {
    it("refreshes on every matching event in the window and clears the bulk labels (H8)", async () => {
      const { result, allViewResets, detailInvalidations, onAllViewReset } = setup();
      act(() => result.current.startBulkJob("keys", ["k1", "k2"]));
      expect([...result.current.translatingKeys].sort()).toEqual(["k1", "k2"]);

      translateEvent("Translate Key");
      expect(allViewResets()).toBe(1);
      expect(onAllViewReset).toHaveBeenCalledTimes(1);
      expect(detailInvalidations()).toBe(1);
      expect(result.current.translatingKeys.size).toBe(0);

      // Events do not consume the window.
      translateEvent("Translate Key");
      expect(allViewResets()).toBe(2);
    });

    it("refreshes after an accepted Auto-translate all on its Translate All event (H9)", () => {
      const { result, allViewResets } = setup();
      act(() => result.current.startBulkJob("all", []));

      translateEvent("Translate All");

      expect(allViewResets()).toBe(1);
    });

    it("treats a missing ResponseKey as either kind", () => {
      const { result, allViewResets } = setup();
      act(() => result.current.startBulkJob("all", []));

      translateEvent();

      expect(allViewResets()).toBe(1);
    });

    it("does not reset the All view or close the window on an event of the other kind (C12)", () => {
      const { result, allViewResets, invalidate, onAllViewReset } = setup();
      act(() => result.current.startBulkJob("all", []));

      translateEvent("Translate Key");

      expect(allViewResets()).toBe(0);
      expect(onAllViewReset).not.toHaveBeenCalled();
      // Paged lists and key details are still refreshed.
      expect(invalidate).toHaveBeenCalledWith(
        expect.objectContaining({ queryKey: localizationQueryKeys.languageKeys.all }),
      );
      expect(invalidate).toHaveBeenCalledWith({
        queryKey: localizationQueryKeys.languageKeys.detailPrefix,
      });

      // The "all" window is still open.
      translateEvent("Translate All");
      expect(allViewResets()).toBe(1);
    });

    it("does nothing to the All view for an event with no open window", () => {
      const { allViewResets } = setup();
      translateEvent("Translate All");
      translateEvent("Translate Key");
      expect(allViewResets()).toBe(0);
    });

    it("clears labels after 60 s and closes the window after 30 minutes without a refresh (C13)", async () => {
      const { result, allViewResets } = setup();
      act(() => result.current.startBulkJob("keys", ["k1"]));

      await advance(BULK_TRANSLATION_MARKER_MS - 1);
      expect(result.current.translatingKeys.has("k1")).toBe(true);
      await advance(1);
      expect(result.current.translatingKeys.has("k1")).toBe(false);

      // Still open just before 30 minutes.
      await advance(TRANSLATION_JOB_EVENT_WINDOW_MS - BULK_TRANSLATION_MARKER_MS - 1_000);
      translateEvent("Translate Key");
      expect(allViewResets()).toBe(1);

      await advance(1_000);
      translateEvent("Translate Key");
      expect(allViewResets()).toBe(1);
    });

    it("clears its marker timers on unmount (C18)", async () => {
      const { result, unmount } = setup();
      act(() => result.current.startBulkJob("keys", ["k1"]));
      unmount();
      expect(vi.getTimerCount()).toBe(0);
    });
  });
});
