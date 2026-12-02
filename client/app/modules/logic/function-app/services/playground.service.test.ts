import { afterEach, describe, expect, it, vi } from "vitest";
import { PlaygroundCallFailed, playgroundService } from "@/modules/logic/function-app/services/playground.service";
import type { ICallSpec } from "@/modules/logic/function-app/utils/playground/build-call";

const spec: ICallSpec = { method: "GET", path: "/orders", headers: { "x-tag": "pg" }, timeoutMs: 1_000, followRedirects: false };

describe("playgroundService.send", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it("sends the project key, no cookies, and reads a cold start from the answer", async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response('{"ok":true}', { status: 200, headers: { "x-fn-cold-start": "true", "x-request-id": "r1" } }));
    vi.stubGlobal("fetch", fetchMock);
    const answer = await playgroundService.send(spec, "T1");
    const [url, init] = fetchMock.mock.calls[0];
    expect(String(url)).toMatch(/\/api\/fn\/orders$/);
    expect(init).toMatchObject({ method: "GET", credentials: "omit", redirect: "manual", headers: { "x-blocks-key": "T1", "x-tag": "pg" } });
    expect(answer).toMatchObject({ status: 200, coldStart: true, requestId: "r1", streamed: false });
  });

  it("no answer within the time limit is a timeout, not an error answer", async () => {
    vi.useFakeTimers();
    vi.stubGlobal(
      "fetch",
      vi.fn((_url: string, init: RequestInit) => new Promise((_resolve, reject) => init.signal?.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError"))))),
    );
    const call = playgroundService.send(spec, "T1");
    vi.advanceTimersByTime(1_001);
    await expect(call).rejects.toEqual(new PlaygroundCallFailed("timeout"));
  });

  it("a network error says nothing ran", async () => {
    vi.stubGlobal("fetch", vi.fn().mockRejectedValue(new TypeError("Failed to fetch")));
    await expect(playgroundService.send(spec, "T1")).rejects.toMatchObject({ reason: "network" });
  });
});
