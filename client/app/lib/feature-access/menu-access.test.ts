import { describe, expect, it } from "vitest";
import { navigationMenus, platformAdminMenus } from "@/constants/navigation-menus";
import type { Menu } from "@/models/menu-models";
import { featureForPage } from "./page-features";
import { leafMenus, menuNameForFeature, menusForAccess, scopedPath } from "./menu-access";

const holds = (features: string[]) => (feature: string) => features.includes(feature);
const ids = (menus: Menu[]): string[] =>
  menus.flatMap((menu) =>
    menu.type === "menu" ? [menu.id, ...ids(menu.children ?? [])] : [`|${menu.id}`],
  );

describe("menu guard: every environment menu belongs to a feature (SPEC37 §12)", () => {
  const ALWAYS_OPEN = new Set(["overview-project", "ai-credits"]);
  const environmentLeaves = leafMenus([...navigationMenus, ...platformAdminMenus]).filter(
    (menu) => !menu.path.startsWith("/app/project/"),
  );

  it.each(environmentLeaves.map((menu) => [menu.id, menu]))(
    "%s has a feature, or is Overview or AI Credits",
    (_id, menu) => {
      if (ALWAYS_OPEN.has(menu.id)) {
        expect(menu.feature).toBeUndefined();
        return;
      }
      expect(menu.feature, `${menu.id} needs a feature`).toBeTruthy();
      // The entry's feature is the feature of the page it opens (Appendix A).
      expect(featureForPage(menu.path.replace(/^\/app\//, ""))).toBe(menu.feature);
    },
  );
});

describe("menusForAccess", () => {
  it("keeps Overview and AI Credits and only the held menus, without empty groups", () => {
    const visible = menusForAccess(navigationMenus, holds(["secrets"]));
    const leaves = leafMenus(visible).map((menu) => menu.id);
    expect(leaves).toContain("overview-project");
    expect(leaves).toContain("ai-credits");
    expect(leaves).toContain("secret-management");
    expect(leaves).not.toContain("my-services");
    expect(leaves).not.toContain("roles");
    expect(ids(visible)).not.toContain("service-identity__authentication");
  });

  it("drops separators that have no entry after them", () => {
    const visible = menusForAccess(navigationMenus, holds([]));
    const list = ids(visible);
    list.forEach((id, index) => {
      if (id.startsWith("|")) expect(list[index + 1]?.startsWith("|") ?? true).toBe(false);
    });
    expect(list[list.length - 1].startsWith("|")).toBe(false);
  });

  it("drops a group whose only entries left are disabled ones (#553)", () => {
    const visible = menusForAccess(navigationMenus, holds([]));
    const groups = visible.filter((menu) => menu.type === "menu" && menu.children?.length);
    expect(ids(visible)).not.toContain("service-identity__secret-management");
    groups.forEach((group) => expect(leafMenus([group])).not.toHaveLength(0));
  });

  it("drops a separator with only disabled entries after it (#553)", () => {
    const visible = menusForAccess(navigationMenus, holds([]));
    visible.forEach((menu, index) => {
      if (menu.type !== "separator") return;
      const rest = visible.slice(index + 1);
      const end = rest.findIndex((item) => item.type === "separator");
      expect(leafMenus(end === -1 ? rest : rest.slice(0, end)), menu.id).not.toHaveLength(0);
    });
  });

  it("an owner keeps everything", () => {
    const visible = menusForAccess(navigationMenus, () => true);
    expect(ids(visible)).toEqual(ids(navigationMenus));
    expect(leafMenus(visible)).toHaveLength(leafMenus(navigationMenus).length);
  });
});

describe("helpers", () => {
  it("names a feature by its sidebar entry", () => {
    expect(menuNameForFeature(navigationMenus, "roles")).toBe("Roles");
    expect(menuNameForFeature(navigationMenus, "missing")).toBeNull();
  });

  it("scopes a menu path to the environment", () => {
    expect(scopedPath("/app/secret-management/secret", "env-1")).toBe(
      "/app/env-1/secret-management/secret",
    );
    expect(scopedPath("relative", "env-1")).toBe("relative");
  });
});
