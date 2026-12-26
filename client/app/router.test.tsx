import { describe, expect, it } from "vitest";
import { matchRoutes, type RouteObject } from "react-router";
import { OIDC_BRANDING_ROUTE_PATH } from "@/routes/oidc-branding-route";

const routes: RouteObject[] = [
  {
    path: "oidc",
    children: [{ index: true }, { path: OIDC_BRANDING_ROUTE_PATH }],
  },
];

describe("OIDC branding routes", () => {
  it("resolves the tenant-level branding URL", () => {
    const matches = matchRoutes(routes, "/oidc/branding");
    expect(matches?.at(-1)?.route.path).toBe("branding");
  });

  it("does not resolve the retired per-client branding URL", () => {
    expect(matchRoutes(routes, "/oidc/client-1/branding")).toBeNull();
  });
});

describe("organization disabled gate placement", () => {
  type RouteNode = { path?: string; element?: unknown; children?: RouteNode[] };

  // Walks a React element tree for the gate component without rendering it.
  const containsGate = (node: unknown, gate: unknown): boolean => {
    if (!node || typeof node !== "object") return false;
    if (Array.isArray(node)) return node.some((child) => containsGate(child, gate));
    const element = node as { type?: unknown; props?: { children?: unknown } };
    return element.type === gate || containsGate(element.props?.children, gate);
  };

  const flatten = (routes: RouteNode[]): RouteNode[] =>
    routes.flatMap((route) => [route, ...flatten(route.children ?? [])]);

  it("wraps only the /app content, so public routes never request auth/me (C11)", async () => {
    const [{ router }, { OrganizationDisabledGate }] = await Promise.all([
      import("@/router"),
      import("@/components/organization-disabled-gate"),
    ]);
    const routes = flatten(router.routes as RouteNode[]);
    const withGate = routes.filter((route) =>
      containsGate(route.element, OrganizationDisabledGate),
    );

    expect(withGate.map((route) => route.path)).toEqual(["/app"]);
    for (const path of ["/login", "/login/callback", "/activate", "/invitation", "/connect"]) {
      expect(routes.some((route) => route.path === path)).toBe(true);
    }
  }, 60_000);
});

describe("monitor module mount", () => {
  const matchedPaths = async (url: string) => {
    const { router } = await import("@/router");
    return (matchRoutes(router.routes, url) ?? [])
      .map(({ route }) => route.path ?? (route.index ? "(index)" : ""))
      .filter(Boolean);
  };

  it("mounts the monitor routes under the environment route at monitor/*", async () => {
    expect(await matchedPaths("/app/env-1/monitor/monitor/m-1")).toEqual([
      "/app",
      ":itemId",
      "monitor",
      "monitor/:id",
    ]);
    expect((await matchedPaths("/app/env-1/monitor/monitor/incidents/m-1")).at(-1)).toBe(
      "monitor/incidents/:id",
    );
    expect((await matchedPaths("/app/env-1/monitor/alert-recipients")).at(-1)).toBe(
      "alert-recipients",
    );
    expect((await matchedPaths("/app/env-1/monitor/dashboard")).at(-1)).toBe("dashboard");
  }, 60_000);

  it("sends the bare monitor area to its index route", async () => {
    expect(await matchedPaths("/app/env-1/monitor")).toEqual([
      "/app",
      ":itemId",
      "monitor",
      "(index)",
    ]);
  }, 60_000);
});

describe("logic module mount", () => {
  const matchedPaths = async (url: string) => {
    const { router } = await import("@/router");
    return (matchRoutes(router.routes, url) ?? [])
      .map(({ route }) => route.path ?? (route.index ? "(index)" : ""))
      .filter(Boolean);
  };

  it("mounts the logic routes straight under the environment route, at the old console's paths", async () => {
    // Not the `*` catch-all (a missed mount would end there).
    const cases: [string, string[]][] = [
      ["/app/env-1/workflow", ["/app", ":itemId", "workflow"]],
      ["/app/env-1/workflow/wf-1", ["/app", ":itemId", "workflow/:id"]],
      ["/app/env-1/schedule", ["/app", ":itemId", "schedule"]],
      ["/app/env-1/schedule/new", ["/app", ":itemId", "schedule/new"]],
      ["/app/env-1/schedule/s-1/edit", ["/app", ":itemId", "schedule/:scheduleId/edit"]],
      ["/app/env-1/schedule/s-1", ["/app", ":itemId", "schedule/:scheduleId"]],
      ["/app/env-1/functions", ["/app", ":itemId", "functions"]],
      ["/app/env-1/functions/f-1", ["/app", ":itemId", "functions/:functionId"]],
      ["/app/env-1/proxy", ["/app", ":itemId", "proxy"]],
      ["/app/env-1/proxy/new", ["/app", ":itemId", "proxy/new"]],
      ["/app/env-1/proxy/p-1/edit", ["/app", ":itemId", "proxy/:proxyId/edit"]],
      ["/app/env-1/proxy/p-1", ["/app", ":itemId", "proxy/:proxyId"]],
      ["/app/env-1/open-in-os/actions", ["/app", ":itemId", "open-in-os/actions"]],
      ["/app/env-1/profile", ["/app", ":itemId", "profile"]],
    ];
    for (const [url, expected] of cases) {
      expect(await matchedPaths(url), url).toEqual(expected);
    }
  }, 60_000);
});

describe("environment route children (os, data, localization, monitor, logic)", () => {
  type RouteNode = { path?: string; index?: boolean; children?: RouteNode[] };

  const environmentChildren = async () => {
    const { router } = await import("@/router");
    const find = (routes: RouteNode[]): RouteNode | undefined => {
      for (const route of routes) {
        if (route.path === ":itemId") return route;
        const found = find(route.children ?? []);
        if (found) return found;
      }
      return undefined;
    };
    const environment = find(router.routes as RouteNode[]);
    if (!environment) throw new Error(":itemId route not found");
    // SPEC37: every page sits under one pathless layout, the environment's feature guard.
    const children = environment.children ?? [];
    const guard = children.length === 1 && !children[0].path ? children[0] : undefined;
    return guard?.children ?? children;
  };

  it("has no two children with the same path, and one index", async () => {
    const children = await environmentChildren();
    const paths = children.filter((child) => !child.index).map((child) => child.path ?? "(layout)");

    const duplicates = paths.filter((path, i) => paths.indexOf(path) !== i);
    expect(duplicates).toEqual([]);
    expect(children.filter((child) => child.index)).toHaveLength(1);
  }, 60_000);

  it("carries every module's routes, monitor under its own segment", async () => {
    const [
      { routes: dataRoutes },
      { routes: localizationRoutes },
      { routes: monitorRoutes },
      { routes: logicRoutes },
    ] = await Promise.all([
      import("@/modules/data/routes"),
      import("@/modules/localization/routes"),
      import("@/modules/monitor/routes"),
      import("@/modules/logic/routes"),
    ]);
    const children = await environmentChildren();
    const paths = children.map((child) => child.path);

    expect(paths).toEqual(expect.arrayContaining(dataRoutes.map((r) => r.path)));
    expect(paths).toEqual(expect.arrayContaining(localizationRoutes.map((r) => r.path)));
    expect(paths).toEqual(expect.arrayContaining(logicRoutes.map((r) => r.path)));
    // The router copies the route objects (it adds ids), so compare the shape, not the identity.
    const pathsOf = (routes: RouteNode[] = []): string[] =>
      routes.flatMap((r) => [r.index ? "(index)" : (r.path ?? "(layout)"), ...pathsOf(r.children)]);
    expect(pathsOf(children.find((child) => child.path === "monitor")?.children)).toEqual(
      pathsOf(monitorRoutes as RouteNode[]),
    );
    // monitor's own paths stay under monitor/: its dashboard would collide with os's.
    expect(monitorRoutes.some((r) => r.path === "dashboard")).toBe(true);
    expect(paths.filter((path) => path === "dashboard")).toHaveLength(1);
  }, 60_000);
});
