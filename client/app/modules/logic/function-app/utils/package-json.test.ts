import { describe, expect, it } from "vitest";
import { OLD_SDK_PACKAGE, SDK_PACKAGE } from "@/modules/logic/function-app/constants/sdk-types";
import { isBlockedModule } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { serveRules } from "@/modules/logic/function-app/test-utils/fn-rules";
import { replacePackage } from "@/modules/logic/function-app/utils/package-json";

describe("replacePackage", () => {
  it("DropsTheOldName_AndAddsTheNewOneAtTheGivenVersion", () => {
    expect(replacePackage({ zod: "3.0.0", [OLD_SDK_PACKAGE]: "0.1.0" }, OLD_SDK_PACKAGE, SDK_PACKAGE, "0.3.0")).toEqual({ zod: "3.0.0", [SDK_PACKAGE]: "0.3.0" });
  });

  it("KeepsAnExistingNewEntry", () => {
    expect(replacePackage({ [OLD_SDK_PACKAGE]: "0.1.0", [SDK_PACKAGE]: "0.2.0" }, OLD_SDK_PACKAGE, SDK_PACKAGE, "0.3.0")).toEqual({ [SDK_PACKAGE]: "0.2.0" });
  });
});

describe("isBlockedModule", () => {
  it("BuiltInDefault_WhileTheServiceIsUnreachable_BlocksNetworkAndProcessModules", () => {
    ["http", "node:https", "node:child_process", "v8"].forEach((name) => expect(isBlockedModule(name)).toBe(true));
    ["fs", "node:fs", "zod", "http-proxy"].forEach((name) => expect(isBlockedModule(name)).toBe(false));
  });

  it("TheServicesList_Wins", () => {
    const restore = serveRules((rules) => ({ ...rules, blockedModules: [{ name: "fs", message: "no" }] }));
    expect(isBlockedModule("fs")).toBe(true);
    expect(isBlockedModule("http")).toBe(false);
    restore();
  });
});
