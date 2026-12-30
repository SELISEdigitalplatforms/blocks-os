import { describe, expect, it } from "vitest";
import { FALLBACK_RULES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import { toRules, toSdkTypes } from "@/modules/logic/function-app/services/fn-rules.service";

describe("toRules", () => {
  it("AnOlderServiceWithoutAGroup_KeepsTheBuiltInGroup_ItsOwnValuesWin", () => {
    const { actions: _left, ...older } = { ...FALLBACK_RULES, version: "v1", workspace: { ...FALLBACK_RULES.workspace, maxSubFolders: 2 } };
    const rules = toRules(older);
    expect(rules.version).toBe("v1");
    expect(rules.workspace.maxSubFolders).toBe(2);
    expect(rules.actions).toEqual(FALLBACK_RULES.actions);
  });

  it("AnAnswerThatIsNotRules_IsAnError", () => {
    expect(() => toRules({ message: "proxy page" })).toThrow();
    expect(() => toRules(null)).toThrow();
  });
});

describe("toSdkTypes", () => {
  it("BothDeclarationFiles_AreNeeded", () => {
    expect(toSdkTypes({ version: "v1", files: { "functions.d.ts": "a", "globals.d.ts": "b" } }).version).toBe("v1");
    expect(() => toSdkTypes({ version: "v1", files: { "functions.d.ts": "a" } })).toThrow();
  });
});
