import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Link, Outlet, RouterProvider, createMemoryRouter, type RouteObject } from "react-router";
import { describe, expect, it, vi } from "vitest";

// The nine routed pages are stubs; the route table is the REAL one from `@/router` (the `:itemId` environment route
// and its children, including the data module's routes and the catch-all).
const stub = (name: string) => ({ default: () => <div data-testid="page">{name}</div> });
vi.mock("@/modules/data/pages/data-gateway-schemas", () => stub("schemas"));
vi.mock("@/modules/data/pages/data-gateway-security", () => stub("security"));
vi.mock("@/modules/data/pages/data-gateway-playground", () => stub("playground"));
vi.mock("@/modules/data/pages/data-gateway-logs", () => stub("logs"));
vi.mock("@/modules/data/pages/data-gateway-analytics", () => stub("analytics"));
vi.mock("@/modules/data/pages/data-gateway-configuration", () => stub("configuration"));
vi.mock("@/modules/data/pages/storage-page", () => stub("storage"));
vi.mock("@/modules/data/pages/storage-search-page", () => stub("storage-search"));
vi.mock("@/modules/data/pages/storage-trash-page", () => stub("storage-trash"));

type Route = RouteObject & { children?: Route[] };

const find = (routes: Route[], path: string): Route | undefined => {
  for (const route of routes) {
    if (route.path === path) return route;
    const found = find(route.children ?? [], path);
    if (found) return found;
  }
  return undefined;
};

async function renderAt(url: string) {
  const { router } = await import("@/router");
  const environment = find(router.routes as Route[], ":itemId")!;
  const user = userEvent.setup();
  const memory = createMemoryRouter(
    [
      {
        path: "/app/:itemId",
        // What the environment layout provides, minus auth and the dashboard chrome: an outlet and two links.
        element: (
          <>
            <Link to="/app/p1/data-gateway/security">to security</Link>
            <Link to="/app/p1/storage/trash">to trash</Link>
            <Outlet />
          </>
        ),
        children: environment.children,
      },
      { path: "*", element: <div data-testid="catch-all">catch-all</div> },
    ],
    { initialEntries: [url] },
  );
  render(<RouterProvider router={memory} />);
  return { user };
}

describe("data module routes in the real router", () => {
  it.each([
    ["/app/p1/data-gateway", "schemas"],
    ["/app/p1/data-gateway/security", "security"],
    ["/app/p1/data-gateway/playground", "playground"],
    ["/app/p1/data-gateway/logs", "logs"],
    ["/app/p1/data-gateway/analytics", "analytics"],
    ["/app/p1/data-gateway/configuration", "configuration"],
    ["/app/p1/storage", "storage"],
    ["/app/p1/storage/search", "storage-search"],
    ["/app/p1/storage/trash", "storage-trash"],
  ])(
    "%s renders the %s page, not the catch-all",
    async (url, page) => {
      await renderAt(url);

      expect(await screen.findByTestId("page")).toHaveTextContent(page);
      expect(screen.queryByTestId("catch-all")).toBeNull();
    },
    60_000,
  );

  it("follows a data-gateway section link and a storage folder link", async () => {
    const { user } = await renderAt("/app/p1/data-gateway");
    expect(await screen.findByTestId("page")).toHaveTextContent("schemas");

    await user.click(screen.getByText("to security"));
    expect(await screen.findByText("security")).toBeInTheDocument();
    expect(screen.queryByTestId("catch-all")).toBeNull();

    await user.click(screen.getByText("to trash"));
    expect(await screen.findByText("storage-trash")).toBeInTheDocument();
    expect(screen.queryByTestId("catch-all")).toBeNull();
  }, 60_000);

  it("shows a loading fallback, not a blank page, while a deep-linked data page loads", async () => {
    await renderAt("/app/p1/data-gateway/logs");

    // The page's chunk is not there yet on the first render: the route's HydrateFallback stands in for it.
    expect(screen.getByRole("status")).toBeInTheDocument();
    expect(await screen.findByTestId("page")).toHaveTextContent("logs");
    expect(screen.queryByRole("status")).toBeNull();
  }, 60_000);

  it("gives every lazy data route a HydrateFallback", async () => {
    const { routes } = await import("@/modules/data/routes");
    for (const route of routes) {
      expect(route.lazy, route.path).toBeDefined();
      expect(route.HydrateFallback, route.path).toBeDefined();
    }
  });

  it("keeps the dashboard index and the data routes apart", async () => {
    // The environment route still has its own index; the data routes add no index of their own.
    const { router } = await import("@/router");
    const itemId = find(router.routes as Route[], ":itemId")!;
    // SPEC37: the environment's pages sit under one pathless layout, the feature guard.
    const [guard] = itemId.children!;
    expect(itemId.children).toHaveLength(1);
    expect(guard.path).toBeUndefined();
    const pages = guard.children!;
    expect(pages.filter((c) => c.index)).toHaveLength(1);
    expect(pages.map((c) => c.path)).toEqual(
      expect.arrayContaining(["data-gateway", "data-gateway/security", "storage", "storage/trash"]),
    );
  }, 60_000);
});
