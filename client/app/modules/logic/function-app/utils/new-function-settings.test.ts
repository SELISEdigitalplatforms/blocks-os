import { beforeEach, describe, expect, it, vi } from "vitest";

const iam = vi.hoisted(() => ({ addPermission: vi.fn() }));
vi.mock("@blocks-idp/iam/services/permission.service", () => ({ permissionService: { addPermission: iam.addPermission } }));

import { NEW_FUNCTION_SETTINGS, newFunctionSettings } from "@/modules/logic/function-app/utils/new-function-settings";

describe("newFunctionSettings", () => {
  beforeEach(() => {
    iam.addPermission.mockReset();
  });

  it("NewFunction_IsPrivate_WithANewPermissionInIam", async () => {
    iam.addPermission.mockResolvedValue({ isSuccess: true, itemId: "p1" });
    const settings = await newFunctionSettings("checkout", true);
    expect(settings.visibility).toBe("private");
    expect(settings.access?.resource).toMatch(/^fn::checkout::[a-z0-9]{8}$/);
  });

  it("IamDown_StillMakesTheFunction_PrivateWithoutAPermission", async () => {
    iam.addPermission.mockRejectedValue(new Error("network"));
    expect(await newFunctionSettings("checkout", true)).toEqual(NEW_FUNCTION_SETTINGS);
  });

  it("NoIamRights_CallsNothing", async () => {
    expect(await newFunctionSettings("checkout", false)).toEqual(NEW_FUNCTION_SETTINGS);
    expect(iam.addPermission).not.toHaveBeenCalled();
  });
});
