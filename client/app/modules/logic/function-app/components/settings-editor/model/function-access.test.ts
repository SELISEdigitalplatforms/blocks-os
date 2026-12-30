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

  it("Public_KeepsOnlyThePermissionName_SoPrivateCanReuseIt", () => {
    const priv: IFunctionSettings = { visibility: "private", access: { resource: NAME } };
    const file = fileOf(priv, setPublic(priv));
    expect(file).toEqual({ visibility: "public", access: { resource: NAME } });
    expect(callerModeOf(file)).toBe("public");
    expect(resourceOf(file)).toBe(NAME);
    expect(fileOf(file, setPrivateResource(resourceOf(file) as string))).toEqual({ visibility: "private", access: { resource: NAME } });
  });

  it("Public_DropsOldRules_TheSaveCheckRefusesThemThere", () => {
    const rules: IFunctionSettings = { access: { roles: ["admin"] } };
    expect(fileOf(rules, setPublic(rules))).toEqual({ visibility: "public" });
    expect(fileOf({}, setPublic({}))).toEqual({ visibility: "public" });
  });

  it("PrivateResource_ReplacesOldRules_TheBuildRefusesBoth", () => {
    expect(fileOf({ access: { roles: ["admin"], combine: "or" } }, setPrivateResource(NAME)).access).toEqual({
      resource: NAME,
    });
  });
});
