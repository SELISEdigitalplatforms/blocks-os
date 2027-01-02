import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { CAPTCHA_PROVIDERS } from "@blocks-idp/captcha/models/captcha";
import { SecretDependentsNotice } from "./secret-dependents-notice";

const items = () => screen.getAllByRole("listitem").map((item) => item.textContent);

describe("SecretDependentsNotice", () => {
  it("names the reCAPTCHA v3 settings 'CAPTCHA — Google reCAPTCHA v3'", () => {
    render(
      <SecretDependentsNotice
        action="delete"
        isLoading={false}
        isError={false}
        dependents={[{ kind: "captcha", id: "captcha-v3", name: "recaptcha-v3" }]}
      />,
    );

    expect(items()).toEqual(["CAPTCHA — Google reCAPTCHA v3"]);
    expect(screen.getByText("In use by 1 configuration")).toBeTruthy();
  });

  it("keeps the names of today's providers and of mail configurations", () => {
    render(
      <SecretDependentsNotice
        action="purge"
        isLoading={false}
        isError={false}
        dependents={[
          { kind: "captcha", id: "c1", name: "hcaptcha" },
          { kind: "captcha", id: "c2", name: "Turnstile" },
          { kind: "mail", id: "m1", name: "Support mailbox" },
        ]}
      />,
    );

    expect(items()).toEqual([
      "CAPTCHA — hCAPTCHA",
      "CAPTCHA — Turnstile",
      "Mail — Support mailbox",
    ]);
  });

  it("does not offer the v3 label as a provider of 'Add Configuration'", () => {
    expect(Object.values(CAPTCHA_PROVIDERS).map((p) => p.label)).not.toContain(
      "Google reCAPTCHA v3",
    );
    expect(Object.keys(CAPTCHA_PROVIDERS)).not.toContain("recaptcha-v3");
  });
});
