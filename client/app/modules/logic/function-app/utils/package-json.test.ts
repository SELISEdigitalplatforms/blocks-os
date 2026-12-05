import { describe, expect, it } from "vitest";
import { OLD_SDK_PACKAGE, SDK_PACKAGE, isBlockedModule } from "@/modules/logic/function-app/constants/blocked-modules";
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
  it("MatchesLintAndBundleLists_WithAndWithoutNodePrefix", () => {
    ["http", "node:https", "dns/promises", "node:child_process", "v8", "node:trace_events", "inspector/promises"].forEach((name) => expect(isBlockedModule(name)).toBe(true));
    ["fs", "node:fs", "zod", "http-proxy"].forEach((name) => expect(isBlockedModule(name)).toBe(false));
  });
});
