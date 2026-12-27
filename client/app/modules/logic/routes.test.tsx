import { beforeAll, describe, expect, it, vi } from "vitest";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { NuqsTestingAdapter } from "nuqs/adapters/testing";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createMemoryRouter, matchRoutes, RouterProvider, type RouteObject } from "react-router";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";

/*
 * Each logic section's internal link, followed through the real router: the href a page actually builds must land on the
 * intended logic route (not os's routes, not the `*` catch-all), and that page must render. Only the services (the data) and
 * the heavy, link-free children (the workflow canvas, Monaco) are stubbed.
 */

const { WORKFLOW_NAME } = vi.hoisted(() => ({ WORKFLOW_NAME: "Invoice sync" }));

vi.mock("@/modules/logic/workflow/services/workflow.service", () => ({
  workflowService: {
    getWorkflows: vi.fn(),
    getWorkflowById: vi.fn().mockResolvedValue({
      isSuccess: true,
      data: {
        itemId: "wf-1",
        name: WORKFLOW_NAME,
        description: "",
        settings: {},
        nodes: [],
        edges: [],
        isDirty: false,
        isPublished: false,
      },
    }),
    getLastSuccessfulExecution: vi.fn().mockResolvedValue(null),
  },
}));
vi.mock("@/modules/logic/workflow/hooks/use-workflow-api", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@/modules/logic/workflow/hooks/use-workflow-api")>();
  return {
    ...actual,
    useGetWorkflows: () => ({
      data: {
        data: [
          {
            itemId: "wf-1",
            name: WORKFLOW_NAME,
            description: "",
            isPublished: false,
            createdDate: "2026-01-01T00:00:00Z",
            lastUpdatedDate: "2026-01-02T00:00:00Z",
          },
        ],
        totalCount: 1,
      },
      isLoading: false,
      isFetching: false,
    }),
  };
});
// The canvas and the other tabs are covered by their own tests.
vi.mock("@/modules/logic/workflow/components/workflow-editor", () => ({
  WorkflowEditor: () => null,
}));
vi.mock("@/modules/logic/workflow/components/workflow-version", () => ({
  WorkflowVersions: () => null,
}));
vi.mock("@/modules/logic/workflow/components/publish-workflow-action", () => ({
  PublishWorkflowAction: () => null,
}));
vi.mock("@/modules/logic/workflow/components/workflow-execution", () => ({
  WorkflowExecutions: () => null,
}));

vi.mock("@/modules/logic/scheduler/hooks/use-schedule-api", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@/modules/logic/scheduler/hooks/use-schedule-api")>();
  const schedule = {
    itemId: "s-1",
    organizationId: "o-1",
    name: "Nightly export",
    description: null,
    payload: "{}",
    cronExpression: "0 2 * * *",
    isActive: true,
  };
  return {
    ...actual,
    useGetSchedules: () => ({
      data: { data: [schedule], totalCount: 1 },
      isLoading: false,
      isFetching: false,
    }),
    useGetScheduleById: () => ({ data: schedule, isLoading: false, isFetched: true }),
  };
});
vi.mock(
  "@/modules/logic/scheduler/components/schedule-executions-tab/schedule-executions-tab",
  () => ({
    ScheduleExecutionsTab: () => null,
  }),
);
// Monaco itself (a large ESM tree and its workers) is not loaded in jsdom: the routes only import its setup.
vi.mock("@/lib/monaco-bundled", () => ({}));
vi.mock("@monaco-editor/react", () => ({
  default: () => null,
  DiffEditor: () => null,
  loader: { init: vi.fn(), config: vi.fn() },
}));

// The Functions page reads the workspace; the routes only need a link that opens a function's page.
vi.mock("@/modules/logic/function-app/pages/functions-page/functions-page", async () => {
  const { useNavigate } = await import("react-router");
  const { useScopedPath } = await import("@seliseblocks/genesis-os");
  const { FUNCTION_APP_ROUTES } =
    await import("@/modules/logic/function-app/constants/function-app.constant");
  return {
    FunctionsPage: () => {
      const navigate = useNavigate();
      const scoped = useScopedPath();
      return (
        <button type="button" onClick={() => navigate(scoped(FUNCTION_APP_ROUTES.DETAIL("fn-1")))}>
          Send invoice
        </button>
      );
    },
  };
});
vi.mock(
  "@/modules/logic/function-app/pages/app-function-detail-page/app-function-detail-page",
  () => ({
    AppFunctionDetailPage: () => <main data-testid="function-detail-page" />,
  }),
);

vi.mock("@/modules/logic/proxy/services", async () => ({
  proxyService: (await import("@/modules/logic/proxy/test-support/mock-proxy-service"))
    .mockProxyService,
}));

type Route = RouteObject & { children?: Route[] };

let appRoutes: Route[] = [];
let environmentRoute: Route;
/** The logic routes exactly as router.tsx spreads them under the environment route (`/app/:itemId`). */
let logicRoutes: Route[] = [];

const flatten = (routes: Route[]): Route[] =>
  routes.flatMap((route) => [route, ...flatten(route.children ?? [])]);

beforeAll(async () => {
  const [{ router }, { routes }] = await Promise.all([
    import("@/router"),
    import("@/modules/logic/routes"),
  ]);
  appRoutes = router.routes as Route[];
  const itemId = flatten(appRoutes).find((route) => route.path === ":itemId");
  if (!itemId) throw new Error("router.tsx has no :itemId route");
  // SPEC37: the environment's pages sit under one pathless layout, the feature guard.
  const pages =
    itemId.children?.length === 1 && !itemId.children[0].path
      ? itemId.children[0].children
      : itemId.children;
  environmentRoute = { ...itemId, children: pages };
  logicRoutes = (pages ?? []).filter((child) => routes.some((r) => r.path === child.path));
  if (logicRoutes.length !== routes.length) {
    throw new Error("router.tsx no longer spreads the logic routes under :itemId");
  }
}, 60_000);

/** The real router's matched branch for an href: route paths, outermost first. */
const branch = (href: string) =>
  (matchRoutes(appRoutes, href) ?? [])
    .map(({ route }) => route.path ?? (route.index ? "(index)" : ""))
    .filter(Boolean);

/** The logic routes under the environment route, plus a catch-all that would show a missed link. */
const renderAt = (url: string) => {
  const router = createMemoryRouter(
    [
      { path: "/app/:itemId", children: logicRoutes },
      { path: "*", element: <p data-testid="catch-all" /> },
    ],
    { initialEntries: [url] },
  );
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } });
  render(
    <QueryClientProvider client={client}>
      <NuqsTestingAdapter>
        <TooltipProvider>
          <RouterProvider router={router} />
        </TooltipProvider>
      </NuqsTestingAdapter>
    </QueryClientProvider>,
  );
  return router;
};

/**
 * Every page is a lazy route: the first render shows LogicPageFallback until the chunk (and the module's i18n, stylesheet and
 * Monaco setup) has loaded, and in the first test of a run that cold import takes longer than Testing Library's default 1 s.
 * Waits for a page's content use this timeout instead.
 */
const LAZY_PAGE = { timeout: 10_000 };

/** Where the module's own link took the router, once it has moved off `from` (the target page's chunk loads first). */
const landedAt = async (router: ReturnType<typeof renderAt>, from: string) => {
  await waitFor(() => expect(router.state.location.pathname).not.toBe(from), LAZY_PAGE);
  return router.state.location.pathname;
};

const ENV = "/app/env-1";

describe("logic routes: each section's internal link resolves through the real router", () => {
  it("workflow list row opens the workflow's page", async () => {
    const router = renderAt(`${ENV}/workflow`);
    await userEvent.click(await screen.findByText(WORKFLOW_NAME, {}, LAZY_PAGE));

    const href = await landedAt(router, `${ENV}/workflow`);
    expect(href).toBe(`${ENV}/workflow/wf-1`);
    expect(branch(href)).toEqual(["/app", ":itemId", "workflow/:id"]);
    // The details page's breadcrumb ends with the workflow's name, and the save button is its toolbar.
    expect(await screen.findByRole("button", { name: /save/i }, LAZY_PAGE)).toBeVisible();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  }, 30_000);

  it("schedule list row opens the schedule's page", async () => {
    const router = renderAt(`${ENV}/schedule`);
    await userEvent.click(await screen.findByText("Nightly export", {}, LAZY_PAGE));

    const href = await landedAt(router, `${ENV}/schedule`);
    expect(href).toBe(`${ENV}/schedule/s-1`);
    expect(branch(href)).toEqual(["/app", ":itemId", "schedule/:scheduleId"]);
    // The router's location moves before React commits the new page (RouterProvider renders in a transition), so the list,
    // whose cron column shows the same text in a <div>, can still be on screen here. Only the details page shows it in <code>.
    expect(await screen.findByText("0 2 * * *", { selector: "code" }, LAZY_PAGE)).toBeVisible();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  }, 30_000);

  it("functions list row opens the function's page", async () => {
    const router = renderAt(`${ENV}/functions`);
    await userEvent.click(await screen.findByText("Send invoice", {}, LAZY_PAGE));

    const href = await landedAt(router, `${ENV}/functions`);
    expect(href).toBe(`${ENV}/functions/fn-1`);
    expect(branch(href)).toEqual(["/app", ":itemId", "functions/:functionId"]);
    expect(await screen.findByTestId("function-detail-page", {}, LAZY_PAGE)).toBeVisible();
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
  }, 30_000);

  it("proxy list row opens the proxy's page", async () => {
    const router = renderAt(`${ENV}/proxy`);
    await userEvent.click(await screen.findByText("Stripe Payments", {}, LAZY_PAGE));

    const href = await landedAt(router, `${ENV}/proxy`);
    expect(href).toBe(`${ENV}/proxy/p1`);
    expect(branch(href)).toEqual(["/app", ":itemId", "proxy/:proxyId"]);
    expect(screen.queryByTestId("catch-all")).not.toBeInTheDocument();
    // The details page shows the name in its breadcrumb and its heading.
    await waitFor(
      () => expect(screen.queryAllByText("Stripe Payments").length).toBeGreaterThan(0),
      LAZY_PAGE,
    );
  }, 30_000);

  it("the old open-in-os/actions bookmark redirects to os's Actions page", async () => {
    const router = renderAt(`${ENV}/open-in-os/actions`);

    await waitFor(
      () => expect(router.state.location.pathname).toBe(`${ENV}/secret-management/actions`),
      LAZY_PAGE,
    );
  });

  it("the old :itemId/profile bookmark redirects to os's profile page", async () => {
    const router = renderAt(`${ENV}/profile`);

    await waitFor(() => expect(router.state.location.pathname).toBe("/app/profile"), LAZY_PAGE);
  });
});

describe("logic mount: no path collides with another area", () => {
  /** Each route's first path segment, `(index)` for an index route; pathless layouts are looked through. */
  const firstSegments = (routes: Route[]): string[] =>
    routes.flatMap((route) => {
      if (route.index) return ["(index)"];
      if (route.path === undefined) return firstSegments(route.children ?? []);
      return [route.path.split("/")[0]];
    });

  it("shares no first segment with os, data, localization or monitor under the environment route", () => {
    const own = new Set(logicRoutes);
    const others = new Set(
      firstSegments((environmentRoute.children ?? []).filter((route) => !own.has(route))),
    );
    const logic = new Set(firstSegments(logicRoutes));

    expect([...logic].filter((segment) => others.has(segment))).toEqual([]);
  });
});
