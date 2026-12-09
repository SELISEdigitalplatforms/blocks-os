import { describe, expect, it } from "vitest";
import { displayHost, normalize } from "./custom-domains";

describe("custom domain hosts", () => {
  it("drops the protocol and every trailing slash, keeping the case for display", () => {
    expect(displayHost("  https://App.example.com/  ")).toBe("App.example.com");
    expect(displayHost("HTTP://app.example.com///")).toBe("app.example.com");
    expect(displayHost("app.example.com")).toBe("app.example.com");
  });

  it("compares hosts without protocol, case or trailing slashes", () => {
    expect(normalize("https://App.example.com/")).toBe("app.example.com");
    expect(normalize("app.example.com")).toBe(normalize("HTTPS://APP.EXAMPLE.COM//"));
  });

  it("reduces a value of slashes only to an empty host", () => {
    expect(displayHost("https:///")).toBe("");
    expect(normalize("/".repeat(10_000))).toBe("");
  });
});
