import { describe, expect, it } from "vitest";
import {
  buildRecaptchaV3FormSchema,
  isValidThreshold,
  recaptchaV3FormDefaults,
} from "./recaptcha-v3-form";

describe("recaptcha v3 form", () => {
  it.each([
    ["0", true],
    ["0.0", true],
    ["0.5", true],
    ["1", true],
    ["1.0", true],
    ["1.01", false],
    ["-0.1", false],
    ["", false],
    [" ", false],
    ["abc", false],
  ])("threshold %j is valid: %s", (value, valid) => {
    expect(isValidThreshold(value)).toBe(valid);
  });

  it("starts an empty set-up at 0.5 and an edit at the saved values, never with a secret", () => {
    expect(recaptchaV3FormDefaults(null)).toEqual({
      captchaKey: "",
      captchaSecret: "",
      threshold: "0.5",
    });
    expect(
      recaptchaV3FormDefaults({
        isEnable: true,
        captchaKey: "k",
        threshold: 0.7,
        secretId: "s",
        secretStatus: "active",
        isUsable: true,
        captchaRuleCount: 0,
      }),
    ).toEqual({ captchaKey: "k", captchaSecret: "", threshold: "0.7" });
  });

  it("needs a secret on a first set-up or a repair, not on an ordinary edit", () => {
    const values = { captchaKey: "k", captchaSecret: "", threshold: "0.5" };
    expect(buildRecaptchaV3FormSchema(true, false).safeParse(values).success).toBe(false);
    expect(buildRecaptchaV3FormSchema(false, true).safeParse(values).success).toBe(false);
    expect(buildRecaptchaV3FormSchema(false, false).safeParse(values).success).toBe(true);
  });
});
