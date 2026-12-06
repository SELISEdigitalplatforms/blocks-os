import { act, render, screen, waitFor } from "@testing-library/react";
import { useImpersonateStore } from "@seliseblocks/genesis-os/store";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { navigationMenus, platformAdminMenus } from "@/constants/navigation-menus";

const h = vi.hoisted(() => ({
  getAccess: vi.fn(),
  dashboardMenus: [] as { id: string }[],
}));

vi.mock("@/pages/platform-admin/platform-admin.service", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/pages/platform-admin/platform-admin.service")>()),
  platformAdminService: { getAccess: h.getAccess, getTenants: vi.fn() },
}));

// Genesis's DashboardRoute renders the real sidebar; here only the menus it is handed matter.
vi.mock("@seliseblocks/genesis-os/layouts", () => ({
  DashboardRoute: ({ navigationMenus: menus }: { navigationMenus: { id: string }[] }) => {
    h.dashboardMenus = menus;
    return <div data-testid="dashboard">{menus.map((menu) => menu.id).join(",")}</div>;
  },
}));

import { ScopedDashboardRoute } from "@/routes/scoped-dashboard-route";
import { PlatformAdminRoute } from "@/pages/platform-admin/platform-admin-route";

const renderSidebar = () =>
  render(
    <MemoryRouter initialEntries={["/app/env-1/dashboard"]}>
      <Routes>
        <Route
          path="/app/:itemId/*"
          element={<ScopedDashboardRoute redirectPaths={[]} navigationMenus={navigationMenus} />}
        />
      </Routes>
    </MemoryRouter>,
    { wrapper: createWrapper() },
  );

const renderGuardedPage = () =>
  render(
    <MemoryRouter initialEntries={["/app/env-1/platform-admin/tenants"]}>
      <Routes>
        <Route
          path="/app/:itemId/platform-admin/tenants"
          element={
            <PlatformAdminRoute>
              <div>tenant list</div>
            </PlatformAdminRoute>
          }
        />
        <Route path="/app/:itemId/dashboard" element={<div>dashboard page</div>} />
      </Routes>
    </MemoryRouter>,
    { wrapper: createWrapper() },
  );

const ROOT_TENANT = "root-tenant";

/** The console's impersonation state: entered the environment, or not yet. */
const setEntered = (entered: boolean, impersonationError: unknown = null) =>
  useImpersonateStore.setState({
    isInitialized: true,
    isImpersonated: entered,
    // The root project: the tenant is the same before and after entering it.
    impersonatedTenantId: entered ? ROOT_TENANT : null,
    originalTenantId: ROOT_TENANT,
    impersonationError,
  });

describe("platform admin menu", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.dashboardMenus = [];
    setEntered(true);
  });

  it("is not part of the shared menu list, so no other sidebar can show it", () => {
    const ids = navigationMenus.map((menu) => menu.id);
    expect(ids).not.toContain("platform-admin");
    expect(platformAdminMenus.map((menu) => menu.id)).toContain("platform-admin");
  });

  it("is added for a platform admin who may read tenants", async () => {
    h.getAccess.mockResolvedValue({ isSuccess: true, isPlatformAdmin: true, canReadTenants: true });

    renderSidebar();

    await waitFor(() =>
      expect(h.dashboardMenus.map((menu) => menu.id)).toContain("platform-admin"),
    );
  });

  it.each([
    ["not a platform admin", { isSuccess: true, isPlatformAdmin: false, canReadTenants: false }],
    [
      "a platform admin without the permission",
      { isSuccess: true, isPlatformAdmin: true, canReadTenants: false },
    ],
  ])("stays hidden for %s", async (_case, response) => {
    h.getAccess.mockResolvedValue(response);

    renderSidebar();

    await waitFor(() => expect(h.getAccess).toHaveBeenCalled());
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(h.dashboardMenus.map((menu) => menu.id)).not.toContain("platform-admin");
  });

  it("asks nothing until the console has entered the environment", async () => {
    setEntered(false);
    h.getAccess.mockResolvedValue({ isSuccess: true, isPlatformAdmin: true, canReadTenants: true });

    renderSidebar();

    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(h.getAccess).not.toHaveBeenCalled();
    expect(h.dashboardMenus.map((menu) => menu.id)).not.toContain("platform-admin");
  });

  it("shows up once the root project is entered, although its tenant did not change", async () => {
    setEntered(false);
    // Like the server: only an impersonated caller is a platform admin.
    h.getAccess.mockImplementation(async () => {
      const entered = useImpersonateStore.getState().isImpersonated;
      return { isSuccess: true, isPlatformAdmin: entered, canReadTenants: entered };
    });
    renderSidebar();
    await new Promise((resolve) => setTimeout(resolve, 0));

    act(() => setEntered(true));

    await waitFor(() =>
      expect(h.dashboardMenus.map((menu) => menu.id)).toContain("platform-admin"),
    );
    expect(h.getAccess).toHaveBeenCalledTimes(1);
  });

  it("stays hidden when the server cannot be asked", async () => {
    h.getAccess.mockRejectedValue(new Error("403"));

    renderSidebar();

    await waitFor(() => expect(h.getAccess).toHaveBeenCalled());
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(h.dashboardMenus.map((menu) => menu.id)).not.toContain("platform-admin");
  });
});

describe("PlatformAdminRoute", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setEntered(true);
  });

  it("waits, instead of sending the caller away, while the environment is being entered", async () => {
    setEntered(false);
    h.getAccess.mockResolvedValue({ isSuccess: true, isPlatformAdmin: true, canReadTenants: true });

    renderGuardedPage();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(screen.queryByText("dashboard page")).toBeNull();

    act(() => setEntered(true));

    expect(await screen.findByText("tenant list")).toBeTruthy();
  });

  it("sends the caller back when entering the environment failed", async () => {
    setEntered(false, new Error("not shared"));

    renderGuardedPage();

    expect(await screen.findByText("dashboard page")).toBeTruthy();
    expect(h.getAccess).not.toHaveBeenCalled();
  });

  it("shows the page to a platform admin", async () => {
    h.getAccess.mockResolvedValue({ isSuccess: true, isPlatformAdmin: true, canReadTenants: true });

    renderGuardedPage();

    expect(await screen.findByText("tenant list")).toBeTruthy();
  });

  it("sends anyone else back to the environment's dashboard", async () => {
    h.getAccess.mockResolvedValue({
      isSuccess: true,
      isPlatformAdmin: false,
      canReadTenants: false,
    });

    renderGuardedPage();

    expect(await screen.findByText("dashboard page")).toBeTruthy();
    expect(screen.queryByText("tenant list")).toBeNull();
  });

  it("sends the caller back when the access check fails", async () => {
    h.getAccess.mockRejectedValue(new Error("network"));

    renderGuardedPage();

    expect(await screen.findByText("dashboard page")).toBeTruthy();
  });
});
