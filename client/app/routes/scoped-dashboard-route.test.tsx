import { render } from "@testing-library/react";
import { useContext } from "react";
import { MemoryRouter } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { Menu } from "@/models/menu-models";
import { accessFromGrants, type FeatureAccess } from "@/lib/feature-access/feature-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";

const h = vi.hoisted(() => ({
  menus: [] as Menu[],
  context: null as FeatureAccess | null,
  access: null as unknown as FeatureAccess,
  admin: { canReadTenants: false, canManageBanners: false },
}));

vi.mock("@seliseblocks/genesis-os/layouts", async () => {
  const { FeatureAccessContext: Context } =
    await import("@/lib/feature-access/feature-access-context");
  return {
    DashboardRoute: (props: { navigationMenus: Menu[] }) => {
      h.menus = props.navigationMenus;
      h.context = useContext(Context);
      return null;
    },
  };
});
vi.mock("@/hooks/use-environment-access", () => ({ useEnvironmentAccess: () => h.access }));
vi.mock("@/pages/platform-admin/use-platform-admin", () => ({
  usePlatformAdminAccess: () => h.admin,
}));

import { navigationMenus } from "@/constants/navigation-menus";
import { leafMenus } from "@/lib/feature-access/menu-access";
import { ScopedDashboardRoute } from "./scoped-dashboard-route";

const access = (
  status: FeatureAccess["status"],
  grants: string[],
  isOwner = false,
): FeatureAccess => ({
  status,
  isOwner,
  ownerName: null,
  environment: "prod",
  retry: vi.fn(),
  ...accessFromGrants(grants, isOwner),
});

const leaves = () => leafMenus(h.menus).map((menu) => menu.id);

const renderRoute = () =>
  render(
    <MemoryRouter>
      <ScopedDashboardRoute
        redirectPaths={{} as never}
        navigationMenus={navigationMenus as never}
      />
    </MemoryRouter>,
  );

describe("ScopedDashboardRoute sidebar (SPEC37 H12, H16, §5)", () => {
  beforeEach(() => {
    h.admin = { canReadTenants: false, canManageBanners: false };
  });

  it("shows a member Overview, Secret and AI Credits only (example 6)", () => {
    h.access = access("ready", ["secrets::view", "secrets::rotate"]);
    renderRoute();
    expect(
      leaves().filter(
        (id) =>
          !id.startsWith("environments") && !["people", "repositories", "settings"].includes(id),
      ),
    ).toEqual(expect.arrayContaining(["overview-project", "secret-management", "ai-credits"]));
    expect(leaves()).not.toContain("roles");
    expect(leaves()).not.toContain("my-services");
    expect(h.context).toBe(h.access);
  });

  it("an owner keeps every menu (H16)", () => {
    h.access = access("ready", [], true);
    renderRoute();
    expect(leaves()).toHaveLength(leafMenus(navigationMenus).length);
  });

  it("while loading, only the menus everyone sees: none is shown and then removed", () => {
    h.access = access("loading", ["*"]);
    renderRoute();
    expect(leaves()).toContain("overview-project");
    expect(leaves()).toContain("ai-credits");
    expect(leaves()).not.toContain("secret-management");
  });

  it("when the access cannot be loaded, Overview and AI Credits stay (C10)", () => {
    h.access = access("error", []);
    renderRoute();
    expect(leaves()).toContain("ai-credits");
    expect(leaves()).not.toContain("users");
  });

  it("platform admin menus need the role and the feature", () => {
    h.admin = { canReadTenants: true, canManageBanners: true };
    h.access = access("ready", ["tenants::view"]);
    renderRoute();
    expect(leaves()).toContain("platform-admin-tenants");
    expect(leaves()).not.toContain("platform-admin-banners");
  });
});
