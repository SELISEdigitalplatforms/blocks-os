import { describe, expect, it } from "vitest";
import { duplicateNameIds, shortId } from "@/modules/logic/lib/secret-names";

describe("duplicateNameIds", () => {
  it("collects every id whose name another variable shares, ignoring case and spaces", () => {
    const ids = duplicateNameIds([
      { id: "1", name: "key" },
      { id: "2", name: " KEY " },
      { id: "3", name: "unique" },
      { id: "4", name: "key" },
    ]);

    expect([...ids].sort()).toEqual(["1", "2", "4"]);
  });

  it("is empty when every name is unique", () => {
    expect(duplicateNameIds([{ id: "1", name: "a" }, { id: "2", name: "b" }]).size).toBe(0);
  });
});

describe("shortId", () => {
  it("cuts long ids to eight characters and leaves short ones alone", () => {
    expect(shortId("6f1c2b9e-aaaa-4bbb-8ccc-000000000001")).toBe("6f1c2b9e…");
    expect(shortId("s-1")).toBe("s-1");
  });
});
