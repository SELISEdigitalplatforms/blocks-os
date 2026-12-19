import { existsSync, readFileSync } from "node:fs";
import path from "node:path";
import { describe, expect, it } from "vitest";
import osShared from "@/i18n/os.shared.en.json";

const app = path.resolve(__dirname, "../..");
// main.tsx renders the app on import, so its markup is checked as source.
const main = readFileSync(path.join(app, "main.tsx"), "utf8");
const i18nIndex = readFileSync(path.join(app, "i18n/index.ts"), "utf8");
const stack = readFileSync(path.join(__dirname, "platform-banner-stack.tsx"), "utf8");

describe("the banner stack replaces the merge announcement (H10, H11)", () => {
  it("mounts the stack once, inside BlocksAppLayout, before the router", () => {
    expect(main.match(/<PlatformBannerStack \/>/g)).toHaveLength(1);
    expect(main).toMatch(/<PlatformBannerStack \/>\s*<RouterProvider router=\{router\} \/>/);
    expect(main.indexOf("<PlatformBannerStack />")).toBeGreaterThan(
      main.indexOf("<BlocksAppLayout"),
    );
    expect(main).toContain(
      'import { PlatformBannerStack } from "@/components/platform-banner/platform-banner-stack";',
    );
  });

  it("leaves no merge announcement: no folder, no import, no mount, no key", () => {
    expect(existsSync(path.join(app, "components/merge-announcement"))).toBe(false);
    expect(main).not.toMatch(/merge-?announcement/i);
    expect(Object.keys(osShared).filter((key) => key.startsWith("MERGE_ANNOUNCEMENT."))).toEqual(
      [],
    );
  });

  it("adds the Notices label and keeps the os.shared key count in i18n/index.ts right", () => {
    expect((osShared as Record<string, string>)["PLATFORM_BANNER.NOTICES"]).toBe("Notices");
    const count = Number(/`os\.shared` \((\d+) keys\)/.exec(i18nIndex)?.[1]);
    expect(count).toBe(Object.keys(osShared).length);
  });

  it("loads the window lazily and the strip directly, so the window stays out of the first load", () => {
    expect(stack).toMatch(/import\("@\/components\/platform-banner\/platform-banner-dialog"\)/);
    expect(stack).not.toMatch(/from "@\/components\/platform-banner\/platform-banner-dialog"/);
    expect(stack).not.toMatch(
      /from "@\/components\/platform-banner\/platform-banner-(details|markdown)"/,
    );
    expect(stack).toContain('from "@/components/platform-banner/platform-banner-strip"');
  });
});
