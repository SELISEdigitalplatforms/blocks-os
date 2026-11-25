import { describe, expect, it } from "vitest";
import {
  dataActionMode,
  dataActionRequestMode,
  dataActionRequestModePatch,
  restPathFromInput,
  restPathInputValue,
  splitPastedRestPath,
} from "@/modules/logic/workflow/utils/data-action-mode";

describe("dataActionMode", () => {
  it.each([
    [{ requestMode: "rest", rawQueryMode: true }, "rest"],
    [{ requestMode: "REST", rawQueryMode: false }, "rest"],
    [{ requestMode: "Rest" }, "rest"],
    [{ requestMode: "graphql", rawQueryMode: true }, "graphql"],
    [{ requestMode: "guided", rawQueryMode: false }, "guided"],
    [{ requestMode: "guided", rawQueryMode: true }, "graphql"],
    [{ requestMode: "other", rawQueryMode: true }, "graphql"],
    [{ requestMode: 1, rawQueryMode: true }, "graphql"],
    [{ rawQueryMode: true }, "graphql"],
    [{ rawQueryMode: false }, "guided"],
    [{ rawQueryMode: null }, "guided"],
    [{ rawQueryMode: "true" }, "guided"],
    [{}, "guided"],
    [null, "guided"],
    [undefined, "guided"],
  ])("%j is %s", (parameters, mode) => {
    expect(dataActionMode(parameters as Record<string, unknown> | null | undefined)).toBe(mode);
  });

  it("the Mode select shows GraphQL for Raw Query and Guided", () => {
    expect(dataActionRequestMode({ requestMode: "graphql", rawQueryMode: true })).toBe("graphql");
    expect(dataActionRequestMode({ rawQueryMode: false })).toBe("graphql");
    expect(dataActionRequestMode({})).toBe("graphql");
    expect(dataActionRequestMode({ requestMode: "rest", rawQueryMode: true })).toBe("rest");
  });

  it("choosing a Mode stores requestMode and turns the Raw Query switch on", () => {
    expect(dataActionRequestModePatch("graphql")).toEqual({ requestMode: "graphql", rawQueryMode: true });
    expect(dataActionRequestModePatch("rest")).toEqual({ requestMode: "rest", rawQueryMode: true });
  });
});

describe("rest path prefix", () => {
  it.each([
    ["/Orders", "Orders"],
    ["//evil", "/evil"],
    ["Orders", "Orders"],
    ["", ""],
  ])("stored %j shows as %j", (stored, shown) => {
    expect(restPathInputValue(stored)).toBe(shown);
  });

  it.each([
    ["Orders", "/Orders"],
    ["/Orders", "/Orders"],
    ["///Orders/1", "/Orders/1"],
    ["{{ $json.name }}", "/{{ $json.name }}"],
    ["", ""],
    ["/", ""],
  ])("typed %j stores %j", (typed, stored) => {
    expect(restPathFromInput(typed)).toBe(stored);
  });
});

describe("splitPastedRestPath", () => {
  it("Example 8: keeps the path and merges the pasted parameters, pasted names winning", () => {
    expect(
      splitPastedRestPath("/Orders?pageNo=2&pageSize=50&select=Title,Qty", {
        pageSize: "10",
        order: "Title:ASC",
      }),
    ).toEqual({
      path: "/Orders",
      params: { pageSize: "50", order: "Title:ASC", pageNo: "2", select: "Title,Qty" },
    });
  });

  it("decodes as the playground does and splits at the first ?", () => {
    expect(splitPastedRestPath("/E?a=x%20y&b=1?2", undefined)).toEqual({
      path: "/E",
      params: { a: "x y", b: "1?2" },
    });
  });

  it("starts from no parameters when the stored value is not an object", () => {
    expect(splitPastedRestPath("/E?a=1", null)).toEqual({ path: "/E", params: { a: "1" } });
    expect(splitPastedRestPath("/E?a=1", ["x"])).toEqual({ path: "/E", params: { a: "1" } });
    expect(splitPastedRestPath("/E?a=1", { n: 5, m: null })).toEqual({
      path: "/E",
      params: { n: "5", m: "", a: "1" },
    });
  });

  it("leaves text without ? alone", () => {
    expect(splitPastedRestPath("/Orders", {})).toBeNull();
  });
});
