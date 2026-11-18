import { describe, expect, it } from "vitest";
import { isParseableUrl } from "@/modules/logic/lib/url";

describe("isParseableUrl", () => {
  it("accepts what `new URL` accepts", () => {
    expect(isParseableUrl("https://api.vendor.com/v1")).toBe(true);
    expect(isParseableUrl("http://localhost:5000")).toBe(true);
  });

  it("refuses text with no scheme or nothing at all", () => {
    expect(isParseableUrl("api.vendor.com")).toBe(false);
    expect(isParseableUrl("")).toBe(false);
  });

  it("keeps the text as typed: it only answers, it never rewrites", () => {
    // zod 4's `.url()` trims and strips tabs; this check is why a form keeps the user's text untouched.
    expect(isParseableUrl(" https://example.com")).toBe(true);
  });
});
