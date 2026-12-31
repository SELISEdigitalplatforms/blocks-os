import { describe, expect, it } from "vitest";
import { isMailtoLink, toSupportLinkText, toSupportLinkUrl } from "./oidc-support-link";

describe("support link", () => {
  it.each([
    ["support@acme.example", "mailto:support@acme.example"],
    ["  first.last+help@mail.acme.example ", "mailto:first.last+help@mail.acme.example"],
    ["mailto:support@acme.example", "mailto:support@acme.example"],
    ["https://acme.example/support", "https://acme.example/support"],
    ["support@acme", "support@acme"],
    ["", null],
    ["   ", null],
  ])("stores %j as %j", (typed, stored) => {
    expect(toSupportLinkUrl(typed)).toBe(stored);
  });

  it.each([
    ["mailto:support@acme.example", "support@acme.example"],
    ["https://acme.example/support", "https://acme.example/support"],
    ["mailto:", "mailto:"],
    [null, ""],
  ])("shows %j as %j", (stored, shown) => {
    expect(toSupportLinkText(stored)).toBe(shown);
  });

  it.each([
    "support@acme.example",
    "mailto:support@acme",
    "mailto:support@acme.example?bcc=other@evil.example",
    "mailto:support@acme.example,other@evil.example",
    "javascript:alert(1)",
  ])("does not take %j for an email link", (value) => {
    expect(isMailtoLink(value)).toBe(false);
  });
});
