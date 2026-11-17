import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { describe, expect, it } from "vitest";
import { matchRoutes } from "react-router";
import oldRoutes from "@/old-routes.json";
import { resolveOldConsoleUrl } from "@/shell/go-route";

/*
 * Every route of the five old routers (os, data, logic, localization, monitor) at the cut-off is a row in
 * `old-routes.json` with the path it has in the merged console. Each row must land on a real route of the
 * real router, not on the `*` catch-all. Logic rows are `pending: "task-24"` until modules/logic/routes.tsx
 * exists; from then on a pending row is a failure (remove the marker).
 */

type Row = { area: string; old: string; new: string; pending?: string };
const rows = oldRoutes as Row[];

// Sample values for the params: the router only needs a segment, and the resolver keeps it as given.
const sample = (path: string) => path.replace(/:\w+/g, "v1").replace(/\*/g, "x");

const logicMounted = existsSync(resolve(__dirname, "modules/logic/routes.tsx"));
const pending = rows.filter((row) => row.pending);
const live = rows.filter((row) => !row.pending);

describe("old console route coverage", () => {
  it("covers all five old routers", () => {
    expect([...new Set(rows.map((row) => row.area))].sort()).toEqual([
      "data",
      "localization",
      "logic",
      "monitor",
      "os",
    ]);
  });

  it("has no duplicate rows", () => {
    const keys = rows.map((row) => `${row.area} ${row.old}`);
    expect(keys.filter((key, i) => keys.indexOf(key) !== i)).toEqual([]);
  });

  it.each(live.map((row) => [row.area, row.old, row.new] as const))(
    "%s %s -> %s has a route",
    async (_area, _old, target) => {
      const { router } = await import("@/router");
      const matches = matchRoutes(router.routes, sample(target));
      expect(matches, `no route for ${target}`).not.toBeNull();
      expect(matches!.at(-1)!.route.path, `${target} fell through to the catch-all`).not.toBe("*");
    },
    30_000,
  );

  it("the go resolver sends each old environment URL to its row's new path", async () => {
    const known = async () => true;
    const environmentRows = rows.filter(
      (row) => row.area !== "os" && row.old.startsWith("/app/:itemId") && !row.pending,
    );
    expect(environmentRows.length).toBeGreaterThan(20);
    for (const row of environmentRows) {
      const rest = sample(row.old).replace(/^\/app\/v1\/?/, "");
      const url = await resolveOldConsoleUrl(row.area, "v1", rest, "", "", known);
      expect(url, `${row.area} ${row.old}`).toBe(sample(row.new));
    }
  });

  it("mounts the old console URL resolver at /app/go/:area/:itemId/*", async () => {
    const { router } = await import("@/router");
    for (const url of ["/app/go/data/env-1/storage", "/app/go/monitor/env-1", "/app/go/logic/env-1/workflow/w1"]) {
      const matches = matchRoutes(router.routes, url);
      expect(matches?.at(-1)?.route.path, url).toBe("go/:area/:itemId/*");
    }
  });

  it("shows the app launcher in the shell of every /app page", async () => {
    const { router } = await import("@/router");
    const app = (router.routes as { path?: string; children?: unknown[] }[])
      .flatMap(function flat(route): { path?: string; element?: unknown; children?: unknown[] }[] {
        return [route, ...(route.children ?? []).flatMap((child) => flat(child as typeof route))];
      })
      .find((route) => route.path === "/app")!;
    const { AppLauncher } = await import("@/shell/app-launcher");
    const contains = (node: unknown): boolean => {
      if (!node || typeof node !== "object") return false;
      if (Array.isArray(node)) return node.some(contains);
      const element = node as { type?: unknown; props?: { children?: unknown } };
      return element.type === AppLauncher || contains(element.props?.children);
    };
    expect(contains(app.element)).toBe(true);
  });

  it("lists the pending rows, and none is left once the logic module is mounted", () => {
    process.stdout.write(
      `pending (Task 24): ${pending.length} logic route(s)\n${pending.map((row) => `  ${row.old}`).join("\n")}\n`,
    );
    expect(pending.every((row) => row.area === "logic" && row.pending === "task-24")).toBe(true);
    if (logicMounted) {
      expect(pending.map((row) => row.old), "modules/logic/routes.tsx exists: drop the pending marker").toEqual([]);
    } else {
      expect(pending.length).toBeGreaterThan(0);
    }
  });
});
