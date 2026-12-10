import { describe, expect, it } from "vitest";
import {
  callerModeOf,
  privateKindOf,
  resourceOf,
  setPrivateResource,
  setPublic,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import { serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const NAME = "fn::orders::k3f9x2ab";

const fileOf = (settings: IFunctionSettings, patch: Partial<IFunctionSettings>) => JSON.parse(serializeSettings({ ...settings, ...patch }));

describe("function access: Public / Private", () => {
  it("MissingVisibility_IsPrivate", () => {
    expect(callerModeOf({})).toBe("private");
    expect(callerModeOf({ visibility: "public" })).toBe("public");
  });

  it("LegacyShapes_AreToldApart_AndKeptAsTheyAre", () => {
    expect(privateKindOf({ access: { resource: "fn::orders::call" } })).toBe("resource");
    expect(privateKindOf({ access: { roles: ["admin"] } })).toBe("legacy-rules");
    expect(privateKindOf({ access: { permissions: ["orders::write"] } })).toBe("legacy-rules");
    expect(privateKindOf({ visibility: "private" })).toBe("none");
    expect(resourceOf({ access: { roles: ["admin"] } })).toBeUndefined();
  });

  it("Public_DropsTheAccessKey_TheSaveCheckRefusesItThere", () => {
    expect(fileOf({ visibility: "private", access: { resource: NAME } }, setPublic())).toEqual({ visibility: "public" });
  });

  it("PrivateResource_ReplacesOldRules_TheBuildRefusesBoth", () => {
    expect(fileOf({ access: { roles: ["admin"], combine: "or" } }, setPrivateResource(NAME)).access).toEqual({
      resource: NAME,
    });
  });
});
