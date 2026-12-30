import { describe, expect, it } from "vitest";
import { guideGaps } from "@/modules/logic/function-app/utils/guide-coverage";

/** A `functions.d.ts` in the layout tsc writes (members at 4 spaces). */
const sdk = (contextMembers: string[]) =>
  [
    "export interface FnResources {",
    "    /** The project database. */",
    "    readonly db: FnDb;",
    "}",
    "export interface FnContext extends FnResources {",
    ...contextMembers.map((member) => `    ${member}: unknown;`),
    "}",
  ].join("\n");

describe("guideGaps", () => {
  it("EveryCtxMemberTheGuideExplains_LeavesNoGap", () => {
    expect(guideGaps(sdk(["request", "user"]))).toEqual([]);
  });

  it("ANewCtxMember_IsAGap", () => {
    expect(guideGaps(sdk(["request", "brandNewThing"]))).toEqual(["guide: ctx.brandNewThing"]);
  });
});
