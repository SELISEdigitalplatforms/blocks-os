import { describe, expect, it } from "vitest";
import { monitorMenuGroup } from "./nav";

describe("monitorMenuGroup", () => {
  it("anchors the group at the monitor area", () => {
    if (monitorMenuGroup.type !== "menu") throw new Error("group is not a menu");
    expect(monitorMenuGroup.id).toBe("monitor");
    expect(monitorMenuGroup.name).toBe("Monitor");
    expect(monitorMenuGroup.path).toBe("/app/monitor");
  });

  it("lists the old monitor console's entries under /app/monitor", () => {
    if (monitorMenuGroup.type !== "menu") throw new Error("group is not a menu");
    const entries = (monitorMenuGroup.children ?? []).map((child) =>
      child.type === "menu" ? [child.id, child.name, child.path] : ["", "", ""],
    );
    expect(entries).toEqual([
      ["monitor__monitor", "Monitor", "/app/monitor/monitor"],
      ["monitor__alert-recipients", "Alert recipients", "/app/monitor/alert-recipients"],
      ["monitor__repos", "Repos", "/app/monitor/repos"],
    ]);
  });
});
