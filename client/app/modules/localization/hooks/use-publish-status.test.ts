import { act, renderHook, waitFor } from "@testing-library/react";
import { focusManager, QueryClientProvider } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { makeTestQueryClient } from "@/modules/localization/test-utils/render";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import type {
  IGetLocalizationTimelineResponse,
  ILocalizationTimelineEntry,
} from "@/modules/localization/models/language";
import {
  CHANGES_SINCE_PAGE_SIZE,
  PUBLISH_MAX_POLLS,
  PUBLISH_POLL_MS,
  PUBLISH_STATUS_REFETCH_MS,
  readStructureChangeMarker,
  recordStructureChange,
  usePublishStatus,
} from "./use-publish-status";

let tenantId = "t1";
vi.mock("@seliseblocks/genesis-os", () => ({
  useProjectStore: () => ({ selectedProject: { tenantId } }),
}));

type TimelinePayload = Parameters<typeof languageManagerService.getLocalizationTimeline>[0];

const entry = (
  overrides: Partial<ILocalizationTimelineEntry> = {},
): ILocalizationTimelineEntry => ({
  operationId: "op",
  logFrom: "KeyController.Delete",
  userName: "Asha",
  userId: "u1",
  createDate: "2026-12-01T10:05:00Z",
  affectedKeysCount: 1,
  ...overrides,
});
const PUBLISHED = entry({
  operationId: "pub-1",
  logFrom: "Published",
  createDate: "2026-12-01T10:00:00Z",
});
const page = (...operations: ILocalizationTimelineEntry[]): IGetLocalizationTimelineResponse => ({
  totalCount: operations.length,
  operations,
});

const isLatest = (p: TimelinePayload) => p.logFromValues?.join(",") === "Published,PublishFailed";
const isLastPublished = (p: TimelinePayload) => p.logFromValues?.join(",") === "Published";
const isChangesSince = (p: TimelinePayload) => !!p.excludeLogFromValues;

let timeline = vi.spyOn(languageManagerService, "getLocalizationTimeline");
const calls = (match: (p: TimelinePayload) => boolean) =>
  timeline.mock.calls.filter(([payload]) => match(payload)).length;

/** Serves the three status requests from the given answers (a function to change them later). */
const serve = (answers: {
  latest?: () => Promise<IGetLocalizationTimelineResponse>;
  lastPublished?: () => Promise<IGetLocalizationTimelineResponse>;
  changesSince?: () => Promise<IGetLocalizationTimelineResponse>;
}) => {
  timeline.mockImplementation((payload) => {
    if (isLatest(payload)) return (answers.latest ?? (() => Promise.resolve(page())))();
    if (isLastPublished(payload))
      return (answers.lastPublished ?? (() => Promise.resolve(page())))();
    return (answers.changesSince ?? (() => Promise.resolve(page())))();
  });
};

const renderStatus = () => {
  const queryClient = makeTestQueryClient();
  const wrapper = ({ children }: { children: ReactNode }) =>
    createElement(QueryClientProvider, { client: queryClient }, children);
  return { queryClient, ...renderHook(() => usePublishStatus(), { wrapper }) };
};

beforeEach(() => {
  tenantId = "t1";
  timeline = vi.spyOn(languageManagerService, "getLocalizationTimeline");
  timeline.mockReset();
  localStorage.clear();
  focusManager.setFocused(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("hooks/use-publish-status — requests", () => {
  it("sends the latest-publish and changes-since requests, and only those two (§6, C10)", async () => {
    serve({ latest: async () => page(PUBLISHED), changesSince: async () => page(entry()) });
    const { result } = renderStatus();

    await waitFor(() => expect(result.current.status.kind).toBe("pending"));
    expect(timeline).toHaveBeenCalledTimes(2);
    expect(timeline).toHaveBeenNthCalledWith(1, {
      pageNumber: 1,
      pageSize: 1,
      logFromValues: ["Published", "PublishFailed"],
    });
    expect(timeline).toHaveBeenNthCalledWith(2, {
      pageNumber: 1,
      pageSize: CHANGES_SINCE_PAGE_SIZE,
      excludeLogFromValues: ["Published", "PublishFailed"],
      createDateRange: { startDate: PUBLISHED.createDate },
    });
  });

  it("sends no start date when nothing was ever published", async () => {
    serve({});
    const { result } = renderStatus();

    await waitFor(() => expect(result.current.status.kind).toBe("clean"));
    expect(
      timeline.mock.calls.find(([p]) => isChangesSince(p))?.[0].createDateRange,
    ).toBeUndefined();
  });

  it("adds a third request for the last Published only when the latest is PublishFailed (C2, C10)", async () => {
    const failed = entry({
      operationId: "f",
      logFrom: "PublishFailed",
      createDate: "2026-12-01T11:00:00Z",
    });
    serve({ latest: async () => page(failed), lastPublished: async () => page(PUBLISHED) });
    const { result } = renderStatus();

    await waitFor(() => expect(result.current.status.kind).toBe("failed"));
    expect(timeline).toHaveBeenCalledTimes(3);
    expect(calls(isLastPublished)).toBe(1);
    expect(timeline.mock.calls.find(([p]) => isChangesSince(p))?.[0].createDateRange).toEqual({
      startDate: PUBLISHED.createDate,
    });
  });

  it("retries a failed request once, skips the changes-since request and stays 'unknown' (C1)", async () => {
    serve({ latest: () => Promise.reject(new Error("403")) });
    const { result } = renderStatus();

    await waitFor(() => expect(calls(isLatest)).toBe(2), { timeout: 4000 });
    await act(async () => {});
    expect(result.current.status.kind).toBe("unknown");
    expect(calls(isChangesSince)).toBe(0);
  });

  it("sends nothing while no project is selected", async () => {
    tenantId = "";
    serve({});
    const { result } = renderStatus();
    await act(async () => {});
    expect(timeline).not.toHaveBeenCalled();
    expect(result.current.status.kind).toBe("unknown");
  });
});

describe("hooks/use-publish-status — browser marker", () => {
  it("shows a module or language change recorded in this browser as 'pending' (H8)", async () => {
    serve({ latest: async () => page(PUBLISHED) });
    const { result } = renderStatus();
    await waitFor(() => expect(result.current.status.kind).toBe("clean"));

    act(() => recordStructureChange("t1", new Date("2026-12-01T12:00:00Z")));
    expect(result.current.status.kind).toBe("pending");
    expect(readStructureChangeMarker("t1")).toBe("2026-12-01T12:00:00.000Z");
  });

  it("keeps the earliest change and removes the marker once a later publish covers it", async () => {
    recordStructureChange("t1", new Date("2026-12-01T09:00:00Z"));
    recordStructureChange("t1", new Date("2026-12-01T09:30:00Z"));
    expect(readStructureChangeMarker("t1")).toBe("2026-12-01T09:00:00.000Z");

    serve({ latest: async () => page(PUBLISHED) });
    const { result } = renderStatus();
    await waitFor(() => expect(result.current.status.kind).toBe("clean"));
    expect(readStructureChangeMarker("t1")).toBeNull();
  });

  it("shows only the selected project's status and marker (C8)", async () => {
    recordStructureChange("t2", new Date("2026-12-01T12:00:00Z"));
    serve({ latest: async () => page(PUBLISHED) });
    const { result, rerender } = renderStatus();
    await waitFor(() => expect(result.current.status.kind).toBe("clean"));

    tenantId = "t2";
    let resolveT2: (value: IGetLocalizationTimelineResponse) => void = () => {};
    serve({ latest: () => new Promise((resolve) => (resolveT2 = resolve)) });
    rerender();
    // t1's answer is never shown for t2.
    expect(result.current.status.kind).toBe("unknown");

    await act(async () => resolveT2(page(PUBLISHED)));
    await waitFor(() => expect(result.current.status.kind).toBe("pending"));
    expect(readStructureChangeMarker("t1")).toBeNull();
  });

  it("renders from the timeline alone when localStorage throws (C7)", async () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new Error("denied");
    });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("denied");
    });
    serve({ latest: async () => page(PUBLISHED) });
    const { result } = renderStatus();

    expect(() => recordStructureChange("t1")).not.toThrow();
    await waitFor(() => expect(result.current.status.kind).toBe("clean"));
  });
});

describe("hooks/use-publish-status — refetch and publish polling", () => {
  // react-query notifies on short timers, so each step of the request chain needs a few ms.
  const flush = async () => {
    for (let tick = 0; tick < 5; tick += 1) await act(() => vi.advanceTimersByTimeAsync(10));
  };
  const advance = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms));

  beforeEach(() => {
    vi.useFakeTimers({
      toFake: ["setTimeout", "clearTimeout", "setInterval", "clearInterval", "Date"],
    });
    vi.setSystemTime(new Date("2026-12-01T13:00:00Z"));
  });

  it("refetches each status query at most once per 60 s, and not while the tab is hidden (C9)", async () => {
    serve({ latest: async () => page(PUBLISHED) });
    renderStatus();
    await flush();
    await flush();
    expect(calls(isLatest)).toBe(1);
    expect(calls(isChangesSince)).toBe(1);

    await advance(PUBLISH_STATUS_REFETCH_MS - 1000);
    expect(calls(isLatest)).toBe(1);
    await advance(1000);
    await flush();
    expect(calls(isLatest)).toBe(2);
    expect(calls(isChangesSince)).toBe(2);

    act(() => focusManager.setFocused(false));
    await advance(PUBLISH_STATUS_REFETCH_MS * 3);
    expect(calls(isLatest)).toBe(2);
    expect(calls(isChangesSince)).toBe(2);
  });

  it("polls every 5 s after Publish, then leaves 'publishing' when a new publish appears (H9, H10)", async () => {
    let latest = page(PUBLISHED);
    serve({ latest: async () => latest });
    const { result } = renderStatus();
    await flush();
    await flush();
    expect(result.current.status.kind).toBe("clean");

    act(() => result.current.onPublishStarted());
    expect(result.current.status.kind).toBe("publishing");
    const before = calls(isLatest);

    await advance(PUBLISH_POLL_MS);
    expect(calls(isLatest)).toBe(before + 1);
    await advance(PUBLISH_POLL_MS);
    expect(calls(isLatest)).toBe(before + 2);
    expect(result.current.status.kind).toBe("publishing");

    latest = page(
      entry({ operationId: "pub-2", logFrom: "Published", createDate: "2026-12-01T13:00:12Z" }),
    );
    await advance(PUBLISH_POLL_MS);
    await flush();
    expect(result.current.status.kind).toBe("clean");
    expect(result.current.isSlow).toBe(false);

    // Back to the 60 s refetch.
    const afterPublish = calls(isLatest);
    await advance(PUBLISH_POLL_MS * 3);
    expect(calls(isLatest)).toBe(afterPublish);
  });

  it("stops after 24 polls (2 min) without a result and reports it as slow (C5)", async () => {
    serve({ latest: async () => page(PUBLISHED), changesSince: async () => page(entry()) });
    const { result } = renderStatus();
    await flush();
    await flush();

    act(() => result.current.onPublishStarted());
    const before = calls(isLatest);
    for (let poll = 0; poll < PUBLISH_MAX_POLLS + 4; poll += 1) await advance(PUBLISH_POLL_MS);

    expect(calls(isLatest) - before).toBeLessThanOrEqual(PUBLISH_MAX_POLLS);
    expect(calls(isLatest) - before).toBeGreaterThanOrEqual(PUBLISH_MAX_POLLS - 1);
    expect(result.current.status.kind).toBe("pending");
    expect(result.current.isSlow).toBe(true);

    // The note stays until the next refetch of the latest publish.
    await advance(PUBLISH_STATUS_REFETCH_MS);
    await flush();
    expect(result.current.isSlow).toBe(false);
  });

  it("a failed publish request never enters 'publishing' (C6): only onPublishStarted does", async () => {
    serve({ latest: async () => page(PUBLISHED) });
    const { result } = renderStatus();
    await flush();
    await flush();
    await advance(PUBLISH_POLL_MS * 2);
    expect(result.current.status.kind).toBe("clean");
    expect(calls(isLatest)).toBe(1);
  });
});
