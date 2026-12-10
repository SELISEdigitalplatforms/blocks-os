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
    const { settings, noRights } = await newFunctionSettings("checkout", true);
    expect(noRights).toBe(false);
    expect(settings.visibility).toBe("private");
    expect(settings.access?.resource).toMatch(/^fn::checkout::[a-z0-9]{8}$/);
  });

  it("IamDown_StillMakesTheFunction_PrivateWithoutAPermission", async () => {
    iam.addPermission.mockRejectedValue(new Error("network"));
    expect(await newFunctionSettings("checkout", true)).toEqual({ settings: NEW_FUNCTION_SETTINGS, noRights: false });
  });

  it.each([401, 403])("IamRefuses_%i_StillMakesTheFunction_AndSaysNoRights", async (status) => {
    iam.addPermission.mockRejectedValue({ status, errors: {} });
    expect(await newFunctionSettings("checkout", true)).toEqual({ settings: NEW_FUNCTION_SETTINGS, noRights: true });
    expect(iam.addPermission).toHaveBeenCalledTimes(1);
  });

  it("NoIamRights_CallsNothing", async () => {
    expect(await newFunctionSettings("checkout", false)).toEqual({ settings: NEW_FUNCTION_SETTINGS, noRights: true });
    expect(iam.addPermission).not.toHaveBeenCalled();
  });
});
