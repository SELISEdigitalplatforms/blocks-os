import { beforeEach, describe, expect, it, vi } from "vitest";
import {
  MAX_HISTORY,
  addCall,
  bodyToFields,
  callPath,
  fieldsToBody,
  loadHistory,
  saveHistory,
  withoutAuthorization,
  type IPlaygroundCall,
} from "@/modules/logic/function-app/utils/playground";

const call = (id: number): IPlaygroundCall => ({ id, functionId: "create-order", method: "POST", path: "/orders", body: "{}", headers: {}, status: 201, durationMs: 38, at: id });

describe("playground history", () => {
  beforeEach(() => globalThis.localStorage.clear());

  it("keeps the newest calls first and never more than the limit", () => {
    const many = Array.from({ length: MAX_HISTORY + 5 }, (_, index) => call(index)).reduce<IPlaygroundCall[]>((list, item) => addCall(list, item), []);
    expect(many).toHaveLength(MAX_HISTORY);
    expect(many[0].id).toBe(MAX_HISTORY + 4);
  });

  it("each user and project has its own list", () => {
    saveHistory("T1", "u1", [call(1)]);
    expect(loadHistory("T1", "u1")).toHaveLength(1);
    expect(loadHistory("T1", "u2")).toEqual([]);
    expect(loadHistory("T2", "u1")).toEqual([]);
  });

  it("broken or blocked storage gives an empty list instead of an error", () => {
    globalThis.localStorage.setItem("fn-playground-history:T1:u1", "{not json");
    expect(loadHistory("T1", "u1")).toEqual([]);
    const blocked = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("quota");
    });
    expect(() => saveHistory("T1", "u1", [call(1)])).not.toThrow();
    blocked.mockRestore();
  });

  it("the Authorization header is dropped before a call is saved", () => {
    expect(withoutAuthorization({ authorization: "Bearer x", "x-a": "1" })).toEqual({ "x-a": "1" });
  });
});

describe("playground form body", () => {
  it("a flat object becomes fields, and numbers stay numbers when it goes back", () => {
    const fields = bodyToFields('{"item":"TEA-01","qty":2,"gift":false}');
    expect(fields?.map((field) => field.name)).toEqual(["item", "qty", "gift"]);
    expect(JSON.parse(fieldsToBody(fields ?? []))).toEqual({ item: "TEA-01", qty: 2, gift: false });
  });

  it("a body with nested data or text that is not JSON cannot use the form", () => {
    expect(bodyToFields('{"items":[{"a":1}]}')).toBeNull();
    expect(bodyToFields("[1,2]")).toBeNull();
    expect(bodyToFields("hello")).toBeNull();
  });

  it("rows without a name are left out", () => {
    expect(JSON.parse(fieldsToBody([{ id: 0, name: " ", value: "x" }]))).toEqual({});
  });

  it("the query joins the path once", () => {
    expect(callPath({ path: "orders", query: "?limit=5" })).toBe("/orders?limit=5");
  });
});
