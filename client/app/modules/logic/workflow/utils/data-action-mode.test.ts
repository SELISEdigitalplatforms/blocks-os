import { describe, expect, it } from "vitest";
import {
  checkNodeRestPath,
  dataActionMode,
  dataActionModePatch,
  dataActionModeValues,
  restPathSuggestions,
  splitPastedRestPath,
} from "@/modules/logic/workflow/utils/data-action-mode";

const BASE = "https://console.example/api/data/gateway";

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

  it("stores requestMode and keeps rawQueryMode in step", () => {
    expect(dataActionModePatch("graphql")).toEqual({ requestMode: "graphql", rawQueryMode: true });
    expect(dataActionModePatch("rest")).toEqual({ requestMode: "rest", rawQueryMode: true });
    expect(dataActionModePatch("guided")).toEqual({ requestMode: "guided", rawQueryMode: false });
  });

  it("offers Guided only while the node is Guided", () => {
    expect(dataActionModeValues({ requestMode: "graphql", rawQueryMode: true })).toEqual([
      "graphql",
      "rest",
    ]);
    expect(dataActionModeValues({ requestMode: "rest", rawQueryMode: true })).toEqual([
      "graphql",
      "rest",
    ]);
    expect(dataActionModeValues({ rawQueryMode: false })).toEqual(["graphql", "rest", "guided"]);
    expect(dataActionModeValues({})).toEqual(["graphql", "rest", "guided"]);
  });
});

describe("checkNodeRestPath", () => {
  it.each([
    ["/Orders/../Users", "dot-segment"],
    ["https://evil.example/x", "not-relative"],
    ["//evil.example/x", "double-slash"],
    ["/Orders/%2e%2e/Users", "dot-segment"],
    ["/http:/x", "scheme"],
    ["/Orders?pageNo=1", "query-or-fragment"],
    ["/a\\b", "backslash"],
    ["/a b", "control-or-space"],
    ["/E/%zz", "bad-escape"],
    ["Orders", "not-relative"],
    ["/Orders/{itemId}", "item-id"],
    ["/Orders/{{$json.id}}/..", "dot-segment"],
  ])("refuses %s as %s", (path, problem) => {
    expect(checkNodeRestPath(path, BASE)).toBe(problem);
  });

  it.each([
    "",
    "/Orders",
    "/Orders:deleteMany",
    "/Orders/{{ $json.id }}",
    "/Orders/{{$json.id}}",
    '/{{$node["Seed"].json.output.entity}}/{{$json.id}}',
    "/{{$json.entity}}:query",
    "/http:x",
  ])("accepts %s", (path) => {
    expect(checkNodeRestPath(path, BASE)).toBeNull();
  });

  it("masks each expression as one plain segment, so a value is never read as a slash", () => {
    // Unmasked, the space inside the braces would be refused as control-or-space.
    expect(checkNodeRestPath("/Orders/{{ $json.a b }}", BASE)).toBeNull();
  });

  it("defaults to the console's own gateway base", () => {
    expect(checkNodeRestPath("/Orders")).toBeNull();
    expect(checkNodeRestPath("/Orders/../x")).toBe("dot-segment");
  });
});

describe("restPathSuggestions", () => {
  const names = ["Orders", "Users"];

  it("offers one path per entity before the first segment names one", () => {
    expect(restPathSuggestions("", names)).toEqual(["/Orders", "/Users"]);
    expect(restPathSuggestions("/Ord", names)).toEqual(["/Orders", "/Users"]);
  });

  it("adds the record and custom-method routes once the first segment names an entity", () => {
    const routes = [
      "/Orders",
      "/Users",
      "/Orders/{itemId}",
      "/Orders:query",
      "/Orders:insertMany",
      "/Orders:updateMany",
      "/Orders:deleteMany",
    ];
    expect(restPathSuggestions("/Orders", names)).toEqual(routes);
    expect(restPathSuggestions("/Orders:del", names)).toEqual(routes);
    expect(restPathSuggestions("/Orders/1", names)).toEqual(routes);
  });

  it("is empty without entity names", () => {
    expect(restPathSuggestions("/Orders", [])).toEqual([]);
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
