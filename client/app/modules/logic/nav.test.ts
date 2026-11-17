import { describe, expect, it } from "vitest";
import { logicMenuGroup } from "./nav";
import { routes } from "./routes";

describe("logicMenuGroup", () => {
  it("anchors the group at the workflow list, the area's first page", () => {
    if (logicMenuGroup.type !== "menu") throw new Error("group is not a menu");
    expect(logicMenuGroup.id).toBe("logic");
    expect(logicMenuGroup.name).toBe("Logic");
    expect(logicMenuGroup.path).toBe("/app/workflow");
  });

  it("lists the old logic console's entries, in its order, at its own paths", () => {
    if (logicMenuGroup.type !== "menu") throw new Error("group is not a menu");
    const entries = (logicMenuGroup.children ?? []).map((child) =>
      child.type === "menu" ? [child.id, child.name, child.path] : ["", "", ""],
    );
    expect(entries).toEqual([
      ["service-schedule", "Schedules", "/app/schedule"],
      ["service-workflow", "Workflow", "/app/workflow"],
      ["service-functions", "Functions", "/app/functions"],
      ["service-proxy", "Proxy", "/app/proxy"],
    ]);
  });

  it("every entry points at a route the module serves", () => {
    if (logicMenuGroup.type !== "menu") throw new Error("group is not a menu");
    const served = new Set((routes ?? []).map((route) => route.path));
    for (const child of logicMenuGroup.children ?? []) {
      if (child.type !== "menu") continue;
      expect(served.has(child.path.replace(/^\/app\//, ""))).toBe(true);
    }
  });
});
