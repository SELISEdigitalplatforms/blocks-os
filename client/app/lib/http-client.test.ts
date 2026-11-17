import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const fetchMock = vi.fn();

const okResponse = () =>
  new Response(JSON.stringify({ ok: true }), {
    status: 200,
    headers: { "content-type": "application/json" },
  });

const lastCall = () => {
  const [url, init] = fetchMock.mock.calls.at(-1) as [string | URL | Request, RequestInit];
  const headers = new Headers(init?.headers as HeadersInit);
  return { url: String(url instanceof Request ? url.url : url), headers };
};

describe("per-area http clients", () => {
  beforeEach(() => {
    vi.resetModules();
    fetchMock.mockReset();
    fetchMock.mockImplementation(async () => okResponse());
    vi.stubGlobal("fetch", fetchMock);
    (window as unknown as { __BLOCKS_ENV__?: Record<string, string> }).__BLOCKS_ENV__ = {
      BLOCKS_X_BLOCKS_KEY: "test-key",
      BLOCKS_IAM_BASE_URL: "https://iam.example.test",
    };
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    delete (window as unknown as { __BLOCKS_ENV__?: unknown }).__BLOCKS_ENV__;
  });

  it("sends api.os requests to /api/os with x-blocks-key", async () => {
    const { api } = await import("./http-client");
    await api.os.get("/projects/list");
    const { url, headers } = lastCall();
    expect(new URL(url, window.location.origin).pathname).toBe("/api/os/projects/list");
    expect(new URL(url, window.location.origin).origin).toBe(window.location.origin);
    expect(headers.get("x-blocks-key")).toBe("test-key");
  });

  it("sends api.data requests to /api/data", async () => {
    const { api } = await import("./http-client");
    await api.data.get("/schemas");
    expect(new URL(lastCall().url, window.location.origin).pathname).toBe("/api/data/schemas");
  });

  it("defines a client for every area", async () => {
    const { api } = await import("./http-client");
    expect(Object.keys(api).sort()).toEqual(["data", "localization", "logic", "monitor", "os"]);
  });

  it("builds externalClient('iam') from BLOCKS_IAM_BASE_URL", async () => {
    const { externalClient } = await import("./http-client");
    await externalClient("iam").get("/v1/ping");
    expect(lastCall().url).toBe("https://iam.example.test/v1/ping");
  });
});
