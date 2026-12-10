import { beforeEach, describe, expect, it } from "vitest";
import { claimChunkReload, isChunkLoadError, RELOAD_WINDOW_MS } from "@/modules/logic/lib/route-error";

describe("route error helpers", () => {
  beforeEach(() => globalThis.sessionStorage.clear());

  it("knows a stale chunk error", () => {
    expect(isChunkLoadError(new TypeError("Failed to fetch dynamically imported module: https://x/a.js"))).toBe(true);
    expect(isChunkLoadError(new Error("Importing a module script failed."))).toBe(true);
    expect(isChunkLoadError(new Error("x is undefined"))).toBe(false);
    expect(isChunkLoadError(null)).toBe(false);
  });

  it("allows one reload per window, then again after it", () => {
    expect(claimChunkReload(1_000_000)).toBe(true);
    expect(claimChunkReload(1_000_000 + 5_000)).toBe(false);
    expect(claimChunkReload(1_000_000 + RELOAD_WINDOW_MS + 1)).toBe(true);
  });
});
