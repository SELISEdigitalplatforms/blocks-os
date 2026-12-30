import { afterEach, describe, expect, it, vi } from "vitest";

const fn = vi.hoisted(() => ({ fnRequest: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/fn-service.client", () => fn);
import { PlaygroundCallFailed, playgroundService } from "@/modules/logic/function-app/services/playground.service";
import type { ICallSpec } from "@/modules/logic/function-app/utils/playground/build-call";

const spec: ICallSpec = { method: "GET", path: "/orders", headers: { "x-tag": "pg" }, followRedirects: false };

describe("playgroundService.send", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it("sends the project key, no cookies, and reads a cold start from the answer", async () => {
    const platform = { server: "envoy", "x-envoy-upstream-service-time": "4", "x-fn-wake-ms": "900" };
    const fetchMock = vi.fn().mockResolvedValue(new Response('{"ok":true}', { status: 200, headers: { "x-fn-cold-start": "true", "x-request-id": "r1", "x-order": "7", ...platform } }));
    vi.stubGlobal("fetch", fetchMock);
    const answer = await playgroundService.send(spec, "T1");
    // The function's own headers only: the platform's are not shown.
    expect(answer.headers).toEqual({ "content-type": "text/plain;charset=UTF-8", "x-request-id": "r1", "x-order": "7" });
    const [url, init] = fetchMock.mock.calls[0];
    expect(String(url)).toMatch(/\/api\/fn\/orders$/);
    expect(init).toMatchObject({ method: "GET", credentials: "omit", redirect: "manual", headers: { "x-blocks-key": "T1", "x-tag": "pg" } });
    expect(answer).toMatchObject({ status: 200, coldStart: true, requestId: "r1", streamed: false });
  });

  it("never sends cookies (credentials omit) and no Authorization of its own", async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response("{}", { status: 200 }));
    vi.stubGlobal("fetch", fetchMock);
    await playgroundService.send(spec, "T1");
    const [, init] = fetchMock.mock.calls[0];
    expect(init).toMatchObject({ credentials: "omit", headers: { "x-blocks-key": "T1" } });
    expect(init.headers.Authorization).toBeUndefined();
  });

  it("a typed x-blocks-key cannot replace the project key", async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response("{}", { status: 200 }));
    vi.stubGlobal("fetch", fetchMock);
    await playgroundService.send({ ...spec, headers: { "X-Blocks-Key": "OTHER", "x-tag": "pg" } }, "T1");
    expect(fetchMock.mock.calls[0][1].headers).toEqual({ "x-tag": "pg", "x-blocks-key": "T1" });
  });

  it("without a project key nothing is sent", async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal("fetch", fetchMock);
    await expect(playgroundService.send(spec, "")).rejects.toBeInstanceOf(PlaygroundCallFailed);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("sets no time limit: a long wait stays pending until Stop", async () => {
    vi.useFakeTimers();
    vi.stubGlobal(
      "fetch",
      vi.fn((_url: string, init: RequestInit) => new Promise((_resolve, reject) => init.signal?.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError"))))),
    );
    const stop = new AbortController();
    const call = playgroundService.send(spec, "T1", { signal: stop.signal });
    const settled = vi.fn();
    call.catch(settled);
    await vi.advanceTimersByTimeAsync(600_000);
    expect(settled).not.toHaveBeenCalled();
    stop.abort();
    await expect(call).rejects.toEqual(new PlaygroundCallFailed("stopped"));
  });

  it("a network error says nothing ran", async () => {
    vi.stubGlobal("fetch", vi.fn().mockRejectedValue(new TypeError("Failed to fetch")));
    await expect(playgroundService.send(spec, "T1")).rejects.toMatchObject({ reason: "network" });
  });
});

describe("playgroundService runs through the inbox", () => {
  it("send an Action and run a schedule call the blocks-functions Playground routes (the OS API has none)", async () => {
    fn.fnRequest.mockResolvedValue({ requestId: "pg-1" });
    await expect(playgroundService.sendAction("bill", "order.created", '{"id":1}')).resolves.toEqual({ requestId: "pg-1" });
    await playgroundService.runSchedule("bill", 2);
    expect(fn.fnRequest.mock.calls).toEqual([
      ["/playground/action", { method: "POST", body: { functionId: "bill", action: "order.created", payload: '{"id":1}' } }],
      ["/playground/schedule", { method: "POST", body: { functionId: "bill", index: 2 } }],
    ]);
  });
});
