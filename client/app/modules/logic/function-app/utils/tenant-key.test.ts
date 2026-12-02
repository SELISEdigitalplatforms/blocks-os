import { describe, expect, it } from "vitest";
import { addressWithTenantKey, isTenantKeyName, withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";

describe("tenant key", () => {
  it("a typed x-blocks-key header in any case is dropped; the project key is set last", () => {
    const headers = withTenantKey({ "X-Blocks-Key": "OTHER", " x-blocks-key ": "OTHER2", "x-tag": "pg" }, "TENANT1");
    expect(headers).toEqual({ "x-tag": "pg", "x-blocks-key": "TENANT1" });
    expect(Object.keys(headers).at(-1)).toBe("x-blocks-key");
  });

  it("a typed x-blocks-key query parameter is replaced by the project key", () => {
    const address = addressWithTenantKey("wss://host/api/fn/chat?room=1&X-BLOCKS-KEY=OTHER&x-blocks-key=OTHER2", "TENANT1");
    const query = new URLSearchParams(address.split("?")[1]);
    expect(query.getAll("x-blocks-key")).toEqual(["TENANT1"]);
    expect(query.get("room")).toBe("1");
    expect(address).not.toContain("OTHER");
    expect(addressWithTenantKey("/api/fn/chat", "T 1")).toBe("/api/fn/chat?x-blocks-key=T+1");
  });

  it("knows the key name in any case", () => {
    expect(isTenantKeyName("X-Blocks-Key")).toBe(true);
    expect(isTenantKeyName("x-blocks-keys")).toBe(false);
  });
});
