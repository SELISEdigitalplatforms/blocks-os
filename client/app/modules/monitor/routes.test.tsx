import { beforeAll, describe, expect, it, vi } from "vitest";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { NuqsTestingAdapter } from "nuqs/adapters/testing";
import { QueryClientProvider } from "@tanstack/react-query";
import { createMemoryRouter, matchRoutes, RouterProvider, type RouteObject } from "react-router";
import { createTestQueryClient } from "@/modules/monitor/test-utils/test-utils";
import { MONITORS } from "@/modules/monitor/test-utils/alert-recipients.fixtures";

/*
 * Each monitor section's internal link, followed through the real router: the href a page actually
 * builds must land on the intended monitor route (not os's routes, not the `*` catch-all), and that
 * page must render. Only the data hooks and the heavy, link-free children are stubbed.
 */

const h = vi.hoisted(() => ({
  incidents: Array.from({ length: 5 }, (_, i) => ({ itemId: `i-${i}` })),
}));

vi.mock("@seliseblocks/genesis-os/store", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os/store")>();
  return {
    ...actual,
    useProjectStore: () => ({ selectedProject: { tenantId: "proj-1", name: "Project" } }),
  };
});
// getRuntimeEnv reads `import.meta.env`, which the externalized package cannot see under vitest.
vi.mock("@seliseblocks/genesis-os/lib", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os/lib")>();
  return { ...actual, getRuntimeEnv: () => "" };
});
// Monitor's `dashboard` element is genesis' DashboardOverview, which fetches the project and its swagger
// endpoints itself. Stubbed with a marker so the test can tell it apart from os's own dashboard page.
vi.mock("@seliseblocks/genesis-os/pages", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os/pages")>();
  return { ...actual, DashboardOverview: () => <main data-testid="genesis-dashboard-overview" /> };
});
vi.mock("@/modules/monitor/hooks/use-alerts", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/modules/monitor/hooks/use-alerts")>();
  return {
    ...actual,
    useGetHealthMonitorList: () => ({
      data: {
        data: [{ itemId: "m-1", name: "API monitor", monitorConfigurationType: 0, isActive: true }],
        totalCount: 1,
      },
      isLoading: false,
    }),
    useGetMonitorById: () => ({
      data: {
        data: {
          name: "API monitor",
          currentStatus: true,
          monitorConfigurationType: 0,
          effectiveMonitorSourceType: 1,
          intervalInSeconds: 30,
          timeoutInSeconds: 45,
          isActive: true,
          url: "https://example.com",
          emails: [],
          createdDate: new Date(Date.now() - 2 * 60 * 60 * 1000).toISOString(),
        },
      },
      isLoading: false,
    }),
    useGetMonitorDetails: () => ({
      data: { statusDuration: "2h", dateRangeSummary: [], monitorIncidents: h.incidents },
      isLoading: false,
      dataUpdatedAt: Date.now(),
    }),
    useGetMonitorDownTime: () => ({
      data: { data: [] },
      isLoading: false,
      dataUpdatedAt: Date.now(),
    }),
    useGetAllIncidentList: () => ({ data: { data: [], totalCount: 0 }, isLoading: false }),
    useGetReposList: () => ({
      data: { data: [{ itemId: "r-1", repoName: "org/payments-api" }] },
      isLoading: false,
      isError: false,
      refetch: vi.fn(),
    }),
  };
});
vi.mock("@/modules/monitor/hooks/use-repos", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/modules/monitor/hooks/use-repos")>();
  return {
    ...actual,
    useGetRepoDetails: () => ({
      data: { data: { repo: { itemId: "r-1", repoName: "org/payments-api" }, build: [] } },
      isLoading: false,
      isError: false,
      error: null,
      refetch: vi.fn(),
    }),
  };
});
vi.mock("@/modules/monitor/hooks/use-alert-recipients", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@/modules/monitor/hooks/use-alert-recipients")>();
  return {
    ...actual,
    useGetAlertRecipients: () => ({
      data: {
        maxEmailsPerMonitor: 10,
        monitors: MONITORS,
        recipients: [],
        monitorsWithoutRecipients: [],
      },
      isLoading: false,
      isError: false,
      error: null,
      isFetching: false,
      refetch: vi.fn(),
    }),
    useDeleteAlertRecipient: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useSaveAlertRecipient: () => ({ mutateAsync: vi.fn(), isPending: false }),
  };
});

// Link-free children with their own suites (charts, dialogs, forms, per-row actions, tab bodies).
vi.mock("@/modules/monitor/components/alert/alert-action", () => ({ default: () => null }));
vi.mock("@/modules/monitor/components/alert/progress-bar", () => ({ default: () => null }));
vi.mock("@/modules/monitor/components/incident/incident-list", () => ({
  default: () => <div data-testid="incident-list" />,
}));
vi.mock("@/modules/monitor/components/monitor/details/response-time", () => ({
  default: () => null,
}));
vi.mock("@/modules/monitor/components/monitor/export/export-report-dialog", () => ({
  ExportReportDialog: () => null,
}));
vi.mock("@/modules/monitor/components/monitor/form/add-monitor-form", () => ({
  AddSingleMonitorForm: () => null,
}));
vi.mock("@/modules/monitor/components/monitor/form/edit-monitor-form", () => ({
  EditSingleMonitorForm: () => null,
}));
vi.mock("@/modules/monitor/components/repos/repo-deployment-logs-tab", () => ({
  RepoDeploymentLogsTab: () => null,
}));
vi.mock("@/modules/monitor/components/repos/sast-tab", () => ({ SastTab: () => null }));
vi.mock("@/modules/monitor/components/repos/sca-tab", () => ({ ScaTab: () => null }));

type Route = RouteObject & { children?: Route[] };

let appRoutes: Route[] = [];
/** The environment route (`/app/:itemId`) of the real router. */
let environmentRoute: Route;
/** The `:itemId` route's own `monitor` child, exactly as router.tsx mounts it. */
let monitorMount: Route;

const flatten = (routes: Route[]): Route[] =>
  routes.flatMap((route) => [route, ...flatten(route.children ?? [])]);

beforeAll(async () => {
  const { router } = await import("@/router");
  appRoutes = router.routes as Route[];
  const itemId = flatten(appRoutes).find((route) => route.path === ":itemId");
  const mount = itemId?.children?.find((route) => route.path === "monitor");
  if (!itemId || !mount) {
    throw new Error("router.tsx no longer mounts the monitor routes at :itemId/monitor");
  }
  environmentRoute = itemId;
  monitorMount = mount;
}, 60_000);

/** The real router's matched branch for an href: route paths, outermost first. */
const branch = (href: string) =>
  (matchRoutes(appRoutes, href) ?? [])
    .map(({ route }) => route.path ?? (route.index ? "(index)" : ""))
    .filter(Boolean);

/** The monitor mount under the environment route, plus a catch-all that would show a missed link. */
const renderAt = (url: string) => {
  const router = createMemoryRouter(
    [
      { path: "/app/:itemId", children: [monitorMount] },
      { path: "*", element: <p data-testid="catch-all" /> },
    ],
    { initialEntries: [url] },
  );
  render(
    <QueryClientProvider client={createTestQueryClient()}>
      <NuqsTestingAdapter>
        <RouterProvider router={router} />
      </NuqsTestingAdapter>
    </QueryClientProvider>,
  );
  return router;
};

/** Where the module's own link took the router, once it has moved off `from`. */
const landedAt = async (router: ReturnType<typeof renderAt>, from: string) => {
  await waitFor(() => expect(router.state.location.pathname).not.toBe(from));
  return router.state.location.pathname;
};

const ENV = "/app/env-1/monitor";

describe("monitor routes: each section's internal link resolves through the real router", () => {
  it("monitor list row opens the monitor's details page", async () => {
    const router = renderAt(`${ENV}/monitor`);
    await userEvent.click(await screen.findByText("API monitor"));

    const href = await landedAt(router, `${ENV}/monitor`);
    expect(href).toBe(`${ENV}/monitor/m-1`);
    expect(branch(href)).toEqual(["/app", ":itemId", "monitor", "monitor/:id"]);
    expect(await screen.findByRole("heading", { level: 1, name: "API monitor" })).toBeVisible();
    expect(screen.getByText("Latest incidents")).toBeInTheDocument();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  });

  it("monitor details 'View all incidents' opens the incident page", async () => {
    const router = renderAt(`${ENV}/monitor/m-1`);
    await userEvent.click(await screen.findByRole("button", { name: "View all incidents" }));

    const href = await landedAt(router, `${ENV}/monitor/m-1`);
    expect(href).toBe(`${ENV}/monitor/incidents/m-1`);
    expect(branch(href)).toEqual(["/app", ":itemId", "monitor", "monitor/incidents/:id"]);
    expect(await screen.findByText("Incidents")).toBeVisible();
    expect(screen.getByTestId("incident-list")).toBeInTheDocument();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  });

  it("monitor card 'Open Alert recipients' opens the alert recipients page", async () => {
    const router = renderAt(`${ENV}/monitor/m-1`);
    await userEvent.click(await screen.findByRole("link", { name: /Open Alert recipients/ }));

    const href = await landedAt(router, `${ENV}/monitor/m-1`);
    expect(href).toBe(`${ENV}/alert-recipients`);
    expect(branch(href)).toEqual(["/app", ":itemId", "monitor", "alert-recipients"]);
    expect(
      await screen.findByRole("heading", { level: 1, name: "Alert recipients" }),
    ).toBeVisible();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  });

  it("repos list row opens the repo's details page", async () => {
    const router = renderAt(`${ENV}/repos`);
    await userEvent.click(await screen.findByText("payments-api"));

    const href = await landedAt(router, `${ENV}/repos`);
    // The list links to the old console's singular `repo/:repoId`; `repos/:repoId` is its alias.
    expect(href).toBe(`${ENV}/repo/r-1`);
    expect(branch(href)).toEqual(["/app", ":itemId", "monitor", "repo/:repoId"]);
    expect(await screen.findByTestId("repo-details-page")).toBeVisible();
    expect(screen.getByRole("heading", { level: 1, name: "payments-api" })).toBeVisible();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  });

  it("the module index sends the area to monitor's own dashboard, not os's", async () => {
    const router = renderAt(ENV);

    const href = await landedAt(router, ENV);
    expect(href).toBe(`${ENV}/dashboard`);
    // os has its own `/app/:itemId/dashboard`: the `monitor` segment is what keeps these apart.
    expect(branch(href)).toEqual(["/app", ":itemId", "monitor", "dashboard"]);
    expect(await screen.findByTestId("genesis-dashboard-overview")).toBeInTheDocument();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  });
});

describe("monitor mount: why it keeps its `monitor/` segment", () => {
  /** Each route's first path segment, `(index)` for an index route; pathless layouts are looked through. */
  const firstSegments = (routes: Route[]): string[] =>
    routes.flatMap((route) => {
      if (route.index) return ["(index)"];
      if (route.path === undefined) return firstSegments(route.children ?? []);
      return [route.path.split("/")[0]];
    });

  it("only the index and `dashboard` would collide with os's routes if mounted without it", () => {
    const os = new Set(
      firstSegments((environmentRoute.children ?? []).filter((route) => route !== monitorMount)),
    );
    const monitor = new Set(firstSegments(monitorMount.children ?? []));

    expect([...monitor].filter((segment) => os.has(segment)).sort()).toEqual([
      "(index)",
      "dashboard",
    ]);
  });
});
