import { describe, expect, it } from "vitest";
import { recaptchaV3RefusalMessage } from "./recaptcha-v3-refusal";

describe("recaptchaV3RefusalMessage", () => {
  it("names the rules that need a captcha, with a singular form", () => {
    expect(
      recaptchaV3RefusalMessage({ errors: { code: "captcha_required_by_api_rules", count: "1" } }),
    ).toBe(
      "1 API needs a captcha. Switch it off for it on the API Verification page, or enable a working reCAPTCHA v2 or hCaptcha configuration first.",
    );
  });

  it("maps each save code to its text", () => {
    expect(recaptchaV3RefusalMessage({ errors: { code: "captcha_v3_threshold_invalid" } })).toBe(
      "Enter a number from 0.0 to 1.0.",
    );
    expect(recaptchaV3RefusalMessage({ errors: { code: "captcha_v3_site_key_required" } })).toBe(
      "Site key is required",
    );
    expect(recaptchaV3RefusalMessage({ errors: { code: "captcha_v3_secret_required" } })).toBe(
      "reCAPTCHA v3 needs an active secret. Enter a new secret key, or unlock the current one under Secrets.",
    );
  });

  it("answers null for anything else", () => {
    expect(recaptchaV3RefusalMessage({ errors: { code: "other" } })).toBeNull();
    expect(recaptchaV3RefusalMessage(new Error("x"))).toBeNull();
  });
});
