import { describe, expect, it } from "vitest";
import {
  accessOf,
  callerModeOf,
  describeAccess,
  resourceProblem,
  setAccess,
  setCallerMode,
  setVisibility,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import { serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const t = (key: string, options?: Record<string, string | number>) => `${key}${options ? JSON.stringify(options) : ""}`;
const fileOf = (settings: IFunctionSettings, patch: Partial<IFunctionSettings>) => JSON.parse(serializeSettings({ ...settings, ...patch }));

const WITH_RULES: IFunctionSettings = {
  visibility: "private",
  access: { roles: ["admin"], permissions: ["orders::write"], roleMatch: "any", permissionMatch: "all", combine: "and" },
};

describe("function access rules", () => {
  it("leaves the access key out of the file when both lists become empty", () => {
    const patch = setAccess(WITH_RULES, { roles: [], permissions: [] });
    expect(fileOf(WITH_RULES, patch)).toEqual({ visibility: "private" });
  });

  it("keeps the lists and the choices when one list has a name", () => {
    const patch = setAccess({}, { roles: ["  admin ", "admin", ""], roleMatch: "all" });
    expect(fileOf({}, patch).access).toEqual({ roles: ["admin"], roleMatch: "all", permissionMatch: "any", combine: "or" });
  });

  it("removes the rules when visibility becomes Anyone, and keeps them for signed-in users", () => {
    expect(fileOf(WITH_RULES, setVisibility("public"))).toEqual({ visibility: "public" });
    expect(fileOf(WITH_RULES, setVisibility("private")).access).toEqual(WITH_RULES.access);
  });

  it("drops names over 128 characters and keeps at most 50", () => {
    const many = Array.from({ length: 60 }, (_, at) => `role-${at}`);
    const patch = setAccess({}, { roles: [...many, "x".repeat(129)] });
    expect(patch.access?.roles).toHaveLength(50);
  });

  it("says OR or AND between the lists and any or all inside each", () => {
    const view = accessOf(WITH_RULES);
    expect(describeAccess(view, (value) => value.toUpperCase(), t)).toBe(
      'ACCESS.MUST_HOLD_AND{"roles":"ACCESS.ONE_ROLE{\\"value\\":\\"ADMIN\\"}","permissions":"ACCESS.ONE_PERMISSION{\\"value\\":\\"ORDERS::WRITE\\"}"}',
    );
    const roles = accessOf({ access: { roles: ["a", "b"], roleMatch: "all" } });
    expect(describeAccess(roles, (value) => value, t)).toBe('ACCESS.MUST_HOLD{"clause":"ACCESS.ALL_ROLES{\\"values\\":\\"a, b\\"}"}');
    expect(describeAccess(accessOf({}), (value) => value, t)).toBe("ACCESS.NO_LIMIT");
  });

  describe("users with a permission (access.resource)", () => {
    it("replaces the role and permission rules with a resource, since the build refuses both together", () => {
      const patch = setCallerMode(WITH_RULES, "permission", "orders");
      expect(fileOf(WITH_RULES, patch)).toEqual({ visibility: "private", access: { resource: "fn::orders::call" } });
      expect(callerModeOf({ ...WITH_RULES, ...patch })).toBe("permission");
    });

    it("keeps an existing resource when the mode is chosen again", () => {
      const settings: IFunctionSettings = { visibility: "private", access: { resource: "fn::a::b" } };
      expect(setCallerMode(settings, "permission", "orders").access).toEqual({ resource: "fn::a::b" });
    });

    it("drops the resource when going back to any signed-in user or to anyone", () => {
      const settings: IFunctionSettings = { visibility: "private", access: { resource: "fn::a::b" } };
      expect(fileOf(settings, setCallerMode(settings, "signed-in", "orders"))).toEqual({ visibility: "private" });
      expect(fileOf(settings, setCallerMode(settings, "public", "orders"))).toEqual({ visibility: "public" });
    });

    it("keeps role rules when switching between signed-in modes without a resource", () => {
      expect(setCallerMode(WITH_RULES, "signed-in", "orders")).toEqual({ visibility: "private" });
    });

    it("refuses a blank or over-long resource like the save check", () => {
      expect(resourceProblem("   ")).toBe("blank");
      expect(resourceProblem("r".repeat(257))).toBe("long");
      expect(resourceProblem("fn::Orders::Create")).toBe("upper");
      expect(resourceProblem("fn::a::b")).toBeNull();
    });
  });
});
