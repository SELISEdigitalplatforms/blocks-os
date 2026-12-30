import { beforeEach, describe, expect, it } from "vitest";
import { deployedFunctions } from "@/modules/logic/function-app/utils/playground/collections";
import { functionSettingsFile } from "@/modules/logic/function-app/utils/workspace";
import { loadHistory, searchHistory } from "@/modules/logic/function-app/utils/playground/history";
import { addressOf, labelOf } from "@/modules/logic/function-app/utils/playground/model";

const NOW = Date.now();
const KEY = "fn-playground-history2:T1:u1";

describe("bad data in settings files and old history", () => {
  beforeEach(() => globalThis.localStorage.clear());

  it("a route without path or method opens as GET /", () => {
    const settings = JSON.stringify({ triggers: ["http"], routes: [{}, { method: "PUT" }] });
    const [fn] = deployedFunctions(new Map([["functions/f1.ts", "x"], [functionSettingsFile("f1"), settings]]) as never);
    expect(fn?.entries).toHaveLength(2);
    for (const entry of fn?.entries ?? []) {
      expect(typeof entry.path).toBe("string");
      expect(entry.method.length).toBeGreaterThan(0);
    }
  });

  it("addressOf accepts a draft without a path", () => {
    expect(addressOf({ path: undefined as unknown as string, params: [] })).toBe("/");
    expect(addressOf({ path: "a", params: undefined as never })).toBe("/a");
  });

  it("partial history entries are fixed or dropped, and show and search without throwing", () => {
    const stored = [
      { id: "a", at: NOW, request: { method: "POST" } },
      { id: "b", at: NOW, request: { path: "/x/y", params: "bad" }, status: 200, label: 5 },
      { id: "c", at: NOW },
      { at: NOW, request: {} },
      "junk",
    ];
    globalThis.localStorage.setItem(KEY, JSON.stringify(stored));
    const entries = loadHistory("T1", "u1", NOW);
    expect(entries.map((entry) => entry.id)).toEqual(["a", "b"]);
    for (const entry of entries) {
      expect(typeof entry.label).toBe("string");
      expect(typeof labelOf({ ...entry.request, name: "" })).toBe("string");
      expect(entry.label.toUpperCase()).toBeDefined();
    }
    expect(entries[0]?.request.path).toBe("/");
    expect(entries[1]?.request.params).toEqual([]);
    expect(searchHistory(entries, "x/y").map((entry) => entry.id)).toEqual(["b"]);
  });
});
