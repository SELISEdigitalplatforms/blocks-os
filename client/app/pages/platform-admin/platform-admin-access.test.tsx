import { act, render, screen, waitFor } from "@testing-library/react";
import { useImpersonateStore } from "@seliseblocks/genesis-os/store";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import {
  navigationMenus,
  platformAdminMenus,
  platformAdminMenusFor,
} from "@/constants/navigation-menus";

const h = vi.hoisted(() => ({
  getAccess: vi.fn(),
  dashboardMenus: [] as { id: string }[],
}));

vi.mock("@/pages/platform-admin/platform-admin.service", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/pages/platform-admin/platform-admin.service")>()),
  platformAdminService: { getAccess: h.getAccess, getTenants: vi.fn() },
}));

// Genesis's DashboardRoute renders the real sidebar; here only the menus it is handed matter.
// SPEC37: the sidebar also follows the member's access; these tests are about the platform admin role, so the
// caller is the project owner, who holds every menu.
vi.mock("@/hooks/use-environment-access", async () => {
  const { OPEN_ACCESS } = await import("@/lib/feature-access/feature-access");
  return { useEnvironmentAccess: () => OPEN_ACCESS };
});
vi.mock("@seliseblocks/genesis-os/layouts", () => ({
  DashboardRoute: ({ navigationMenus: menus }: { navigationMenus: { id: string }[] }) => {
    h.dashboardMenus = menus;
    return <div data-testid="dashboard">{menus.map((menu) => menu.id).join(",")}</div>;
  },
}));

import { ScopedDashboardRoute } from "@/routes/scoped-dashboard-route";
import {
  PlatformAdminIndexRedirect,
  PlatformAdminRoute,
} from "@/pages/platform-admin/platform-admin-route";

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

const childIds = (menus: { id: string; children?: { id: string }[] }[]) =>
  menus.find((menu) => menu.id === "platform-admin")?.children?.map((child) => child.id) ?? [];

describe("platform admin menu per permission", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.dashboardMenus = [];
    setEntered(true);
  });

  it.each([
    [
      { canReadTenants: true, canManageBanners: true },
      ["platform-admin-tenants", "platform-admin-banners"],
    ],
    [{ canReadTenants: true, canManageBanners: false }, ["platform-admin-tenants"]],
    [{ canReadTenants: false, canManageBanners: true }, ["platform-admin-banners"]],
  ])("lists only the pages the caller may open (%o)", (access, expected) => {
    expect(childIds(platformAdminMenusFor(access))).toEqual(expected);
  });

  it("is empty without either permission", () => {
    expect(platformAdminMenusFor({ canReadTenants: false, canManageBanners: false })).toEqual([]);
  });

  it("names the parent and both pages", () => {
    const parent = platformAdminMenusFor({ canReadTenants: true, canManageBanners: true }).find(
      (menu) => menu.id === "platform-admin",
    );
    expect(parent?.name).toBe("Platform Admin");
    expect(parent?.desc).toBeTruthy();
    expect(parent?.children?.map((child) => [child.name, Boolean(child.desc)])).toEqual([
      ["All Tenants", true],
      ["Banners", true],
    ]);
  });

  it("gives Banners its path and texts", () => {
    const banners = platformAdminMenus
      .find((menu) => menu.id === "platform-admin")
      ?.children?.find((child) => child.id === "platform-admin-banners");
    expect(banners?.path).toBe("/app/platform-admin/banners");
    expect(banners?.name).toBe("Banners");
    expect(banners?.desc).toBe("Notices at the top of every Blocks app");
  });

  it("is added with only Banners for a platform admin who may only manage banners", async () => {
    h.getAccess.mockResolvedValue({
      isSuccess: true,
      isPlatformAdmin: true,
      canReadTenants: false,
      canManageBanners: true,
    });

    renderSidebar();

    await waitFor(() => expect(childIds(h.dashboardMenus)).toEqual(["platform-admin-banners"]));
  });

  it("ignores manage-banners when the caller is not a platform admin", async () => {
    h.getAccess.mockResolvedValue({
      isSuccess: true,
      isPlatformAdmin: false,
      canReadTenants: false,
      canManageBanners: true,
    });

    renderSidebar();

    await waitFor(() => expect(h.getAccess).toHaveBeenCalled());
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(h.dashboardMenus.map((menu) => menu.id)).not.toContain("platform-admin");
  });
});

const renderAdminPath = (path: string) =>
  render(
    <MemoryRouter initialEntries={[path]}>
      <Routes>
        <Route path="/app/:itemId/platform-admin" element={<PlatformAdminIndexRedirect />} />
        <Route
          path="/app/:itemId/platform-admin/tenants"
          element={
            <PlatformAdminRoute>
              <div>tenant list</div>
            </PlatformAdminRoute>
          }
        />
        <Route
          path="/app/:itemId/platform-admin/banners"
          element={
            <PlatformAdminRoute capability="canManageBanners">
              <div>banner list</div>
            </PlatformAdminRoute>
          }
        />
        <Route path="/app/:itemId/dashboard" element={<div>dashboard page</div>} />
      </Routes>
    </MemoryRouter>,
    { wrapper: createWrapper() },
  );

const grant = (canReadTenants: boolean, canManageBanners: boolean) =>
  h.getAccess.mockResolvedValue({
    isSuccess: true,
    isPlatformAdmin: true,
    canReadTenants,
    canManageBanners,
  });

describe("PlatformAdminRoute per capability", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setEntered(true);
  });

  it("opens Banners with manage-banners alone", async () => {
    grant(false, true);
    renderAdminPath("/app/env-1/platform-admin/banners");
    expect(await screen.findByText("banner list")).toBeTruthy();
  });

  it("sends a tenants-only admin away from Banners", async () => {
    grant(true, false);
    renderAdminPath("/app/env-1/platform-admin/banners");
    expect(await screen.findByText("dashboard page")).toBeTruthy();
  });

  it("sends a banners-only admin away from All tenants", async () => {
    grant(false, true);
    renderAdminPath("/app/env-1/platform-admin/tenants");
    expect(await screen.findByText("dashboard page")).toBeTruthy();
  });
});

describe("/platform-admin", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setEntered(true);
  });

  it.each([
    [true, true, "tenant list"],
    [true, false, "tenant list"],
    [false, true, "banner list"],
    [false, false, "dashboard page"],
  ])("with read-tenants %s and manage-banners %s opens %s", async (tenants, banners, page) => {
    grant(tenants, banners);
    renderAdminPath("/app/env-1/platform-admin");
    expect(await screen.findByText(page)).toBeTruthy();
  });
});
