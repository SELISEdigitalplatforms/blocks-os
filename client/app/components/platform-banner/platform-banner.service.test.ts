import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const httpGet = vi.hoisted(() => vi.fn());
vi.mock("@/lib/http/http-client", () => ({ http: { get: httpGet } }));

import {
  PLATFORM_BANNERS_ACTIVE_ENDPOINT,
  GET_ACTIVE_TIMEOUT_MS,
  PlatformBannersUnavailableError,
  getActivePlatformBanners,
} from "@/components/platform-banner/platform-banner.service";

const banner = {
  id: "a1",
  version: 3,
  type: "Warning",
  message: "Roles change today.",
  isClosable: true,
  details: null,
};

type Get = (url: string, headers: unknown, options: { signal: AbortSignal }) => Promise<unknown>;

/** Other code in the test environment may use the shared http client too; only GetActive is answered. */
const onGetActive = (impl: Get) =>
  httpGet.mockImplementation((url: string, headers: unknown, options: { signal: AbortSignal }) =>
    url.startsWith(PLATFORM_BANNERS_ACTIVE_ENDPOINT)
      ? impl(url, headers, options)
      : new Promise(() => undefined),
  );

const getActiveCalls = () =>
  httpGet.mock.calls.filter(([url]) => String(url).startsWith(PLATFORM_BANNERS_ACTIVE_ENDPOINT));

describe("getActivePlatformBanners", () => {
  beforeEach(() => {
    httpGet.mockReset();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it("asks GetActive for blocks-os with an abort signal and returns the banners", async () => {
    onGetActive(async () => ({ isSuccess: true, banners: [banner] }));

    await expect(getActivePlatformBanners()).resolves.toEqual([banner]);

    expect(getActiveCalls()).toHaveLength(1);
    const [url, headers, options] = getActiveCalls()[0];
    expect(url).toBe("/api/os/PlatformBanners/GetActive?service=blocks-os");
    expect(headers).toBeUndefined();
    expect(options.signal).toBeInstanceOf(AbortSignal);
  });

  it.each([
    ["isSuccess false", { isSuccess: false, banners: [] }],
    ["no banners", { isSuccess: true }],
    ["no body", undefined],
  ])("treats %s as a failure", async (_label, response) => {
    onGetActive(async () => response);

    await expect(getActivePlatformBanners()).rejects.toBeInstanceOf(
      PlatformBannersUnavailableError,
    );
  });

  it("gives that failure a status, so error reporting leaves it alone", () => {
    expect(new PlatformBannersUnavailableError().status).toBe(200);
  });

  it("passes request failures on", async () => {
    onGetActive(async () => {
      throw new Error("500");
    });

    await expect(getActivePlatformBanners()).rejects.toThrow("500");
  });

  it("aborts the request after 5 seconds", async () => {
    vi.useFakeTimers();
    let signal: AbortSignal | undefined;
    onGetActive((_url, _headers, options) => {
      signal = options.signal;
      return new Promise(() => undefined);
    });

    void getActivePlatformBanners();
    vi.advanceTimersByTime(GET_ACTIVE_TIMEOUT_MS - 1);
    expect(signal?.aborted).toBe(false);
    vi.advanceTimersByTime(1);

    expect(GET_ACTIVE_TIMEOUT_MS).toBe(5_000);
    expect(signal?.aborted).toBe(true);
  });

  it("aborts the request when the query's signal aborts", async () => {
    let signal: AbortSignal | undefined;
    onGetActive((_url, _headers, options) => {
      signal = options.signal;
      return new Promise(() => undefined);
    });
    const query = new AbortController();

    void getActivePlatformBanners(query.signal);
    expect(signal?.aborted).toBe(false);
    query.abort();

    expect(signal?.aborted).toBe(true);
  });

  it("starts aborted when the query's signal already aborted", async () => {
    onGetActive(async () => ({ isSuccess: true, banners: [] }));
    const query = new AbortController();
    query.abort();

    await getActivePlatformBanners(query.signal);

    expect(getActiveCalls()[0][2].signal.aborted).toBe(true);
  });
});
