import { readFileSync } from "node:fs";
import path from "node:path";
import { describe, expect, it } from "vitest";
import osShared from "@/i18n/os.shared.en.json";

// main.tsx renders the app on import, so its markup is checked as source.
const main = readFileSync(path.join(__dirname, "main.tsx"), "utf8");

describe("platform banners", () => {
  it("come from genesis-os: turned on in BlocksAppLayout, with no second stack", () => {
    expect(main).toMatch(
      /<BlocksAppLayout\s+config=\{\{\s+name: SERVICE_NAME,\s+platformBanners: true,/,
    );
    expect(main).not.toContain("PlatformBannerStack");
  });

  it("leave no texts of their own in os.shared, whose key count in i18n/index.ts stays right", () => {
    const index = readFileSync(path.join(__dirname, "i18n/index.ts"), "utf8");
    const keys = Object.keys(osShared);
    expect(keys.filter((key) => key.startsWith("PLATFORM_BANNER."))).toEqual([]);
    expect(Number(/`os\.shared` \((\d+) keys\)/.exec(index)?.[1])).toBe(keys.length);
  });
});
