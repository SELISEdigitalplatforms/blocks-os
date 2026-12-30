import { describe, expect, it } from "vitest";
import { errorHelp, GENERIC_ERROR_HELP } from "@/modules/logic/function-app/constants/guide-errors";

describe("errorHelp", () => {
  it.each([
    "FN_ORIGIN_NOT_ALLOWED",
    "FN_ACCESS_CHANGED",
    "FN_TENANT_PAUSED",
    "FN_WAKING",
    "FN_DB_QUOTA",
    "FN_DB_LIMIT",
    "FN_DB_RATE_LIMIT",
    "FN_DB_UNSAFE_INPUT",
  ])("%s_HasAPlainSentenceAndAFix", (code) => {
    const help = errorHelp(code);
    expect(help).not.toBe(GENERIC_ERROR_HELP);
    expect(help.plain.length).toBeGreaterThan(10);
    expect(help.fix.length).toBeGreaterThan(10);
  });

  it("UnknownCode_GivesTheGenericHelp", () => {
    expect(errorHelp("FN_NOT_A_CODE")).toBe(GENERIC_ERROR_HELP);
  });
});
