import { describe, expect, it } from "vitest";
import { MANAGE_RESOURCE, manageAccessOf } from "@/modules/logic/function-app/hooks/use-manage-access";

describe("manageAccessOf", () => {
  it("KnownNo_WhenNoRoleOfTheUserIsOnThePermission", () => {
    expect(manageAccessOf({ roles: { default: ["viewer"] } }, ["admin"])).toBe(false);
  });

  it("Yes_WhenARoleMatches_OrThePermissionIsGivenDirectly", () => {
    expect(manageAccessOf({ roles: { default: ["admin"] } }, ["admin"])).toBe(true);
    expect(manageAccessOf({ roles: ["viewer"], permissions: { default: [MANAGE_RESOURCE] } }, null)).toBe(true);
  });

  it("Unknown_WhenIamDoesNotShowTheUserOrThePermission_SoTheServerStaysTheJudge", () => {
    expect(manageAccessOf(undefined, ["admin"])).toBeNull();
    expect(manageAccessOf({ roles: { default: ["viewer"] } }, null)).toBeNull();
    expect(manageAccessOf({ roles: {} }, ["admin"])).toBeNull();
  });
});
