import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import {
  MODULE_BADGE_HUE_COUNT,
  MODULE_BADGE_PALETTE,
  buildModuleBadgeColorMap,
  getModuleBadgeColorClass,
} from "./module-badge";

const css = readFileSync(join(__dirname, "../../../styles/globals.css"), "utf8");

// Plain string search instead of a RegExp built from the token (OpenGrep detect-non-literal-regexp):
// the first `--color-<token>:` declaration whose value is a six-digit hex colour.
const HEX_COLOUR = /^#[0-9a-fA-F]{6}/;
const themeHex = (token: string): string => {
  const declaration = `--color-${token}:`;
  for (let at = css.indexOf(declaration); at >= 0; at = css.indexOf(declaration, at + 1)) {
    const match = HEX_COLOUR.exec(css.slice(at + declaration.length).trimStart());
    if (match) return match[0];
  }
  throw new Error(`--color-${token} is not a hex colour in globals.css`);
};

const toLinear = (value: number) =>
  value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
const linearRgb = (hex: string) =>
  [1, 3, 5].map((start) => toLinear(Number.parseInt(hex.slice(start, start + 2), 16) / 255));
const luminance = (hex: string) => {
  const [red, green, blue] = linearRgb(hex);
  return 0.2126 * red + 0.7152 * green + 0.0722 * blue;
};
const contrast = (first: string, second: string) => {
  const [high, low] = [luminance(first), luminance(second)].sort((a, b) => b - a);
  return (high + 0.05) / (low + 0.05);
};
const oklab = (hex: string) => {
  const [red, green, blue] = linearRgb(hex);
  const l = Math.cbrt(0.4122214708 * red + 0.5363325363 * green + 0.0514459929 * blue);
  const m = Math.cbrt(0.2119034982 * red + 0.6806995451 * green + 0.1073969566 * blue);
  const s = Math.cbrt(0.0883024619 * red + 0.2817188376 * green + 0.6299787005 * blue);
  return [
    0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s,
    1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s,
    0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s,
  ];
};
const distance = (first: string, second: string) => {
  const [a, b] = [oklab(first), oklab(second)];
  return Math.hypot(a[0] - b[0], a[1] - b[1], a[2] - b[2]);
};

// "bg-red-200" -> "red-200"; `dark` picks the dark: variant.
const COLOUR_TOKEN = /^[a-z]+-\d+/;
const token = (classes: string, utility: "bg" | "text", dark: boolean) => {
  const prefix = `${dark ? "dark:" : ""}${utility}-`;
  for (const name of classes.split(/\s+/)) {
    const match = name.startsWith(prefix) ? COLOUR_TOKEN.exec(name.slice(prefix.length)) : null;
    if (match) return match[0];
  }
  throw new Error(`no ${prefix} class in "${classes}"`);
};

describe("module badge palette", () => {
  for (const dark of [false, true]) {
    const mode = dark ? "dark" : "light";

    it(`text stands out clearly from its fill in ${mode} mode`, () => {
      for (const classes of MODULE_BADGE_PALETTE) {
        const ratio = contrast(
          themeHex(token(classes, "bg", dark)),
          themeHex(token(classes, "text", dark)),
        );
        expect(ratio, classes).toBeGreaterThanOrEqual(6.5);
      }
    });

    it(`the first modules get fills far apart from each other in ${mode} mode`, () => {
      // A tenant with up to 9 modules gets hues that are clearly apart; the later ones fill the gaps.
      const colours = MODULE_BADGE_PALETTE.slice(0, 9).map((classes) =>
        themeHex(token(classes, "bg", dark)),
      );
      for (let i = 0; i < colours.length; i++) {
        for (let j = i + 1; j < colours.length; j++) {
          expect(
            distance(colours[i], colours[j]),
            `${MODULE_BADGE_PALETTE[i]} vs ${MODULE_BADGE_PALETTE[j]}`,
          ).toBeGreaterThanOrEqual(0.03);
        }
      }
    });

    it(`no two of the first ${MODULE_BADGE_HUE_COUNT} fills are the same colour in ${mode} mode`, () => {
      const fills = MODULE_BADGE_PALETTE.slice(0, MODULE_BADGE_HUE_COUNT).map((classes) =>
        themeHex(token(classes, "bg", dark)),
      );
      expect(new Set(fills).size).toBe(fills.length);
    });
  }

  it(`gives each of the first ${MODULE_BADGE_HUE_COUNT} modules its own hue, not another shade of a used one`, () => {
    // "bg-red-200" -> "red": two shades of one hue (the old iam red-800 next to file-manager red-900) look alike.
    const hues = MODULE_BADGE_PALETTE.slice(0, MODULE_BADGE_HUE_COUNT).map((classes) =>
      token(classes, "bg", false).replace(/-\d+$/, ""),
    );
    expect(new Set(hues).size).toBe(MODULE_BADGE_HUE_COUNT);
  });

  it("uses every palette entry only once", () => {
    expect(new Set(MODULE_BADGE_PALETTE).size).toBe(MODULE_BADGE_PALETTE.length);
  });

  const modules = Array.from({ length: MODULE_BADGE_PALETTE.length }, (_, index) => ({
    itemId: `module-${index}`,
    createDate: new Date(Date.UTC(2026, 0, 1 + index)).toISOString(),
  }));

  it("gives every module its own colour while the palette lasts", () => {
    const colorMap = buildModuleBadgeColorMap(modules);
    const used = new Set(
      modules.map((module) => getModuleBadgeColorClass(module.itemId, colorMap)),
    );
    expect(used.size).toBe(modules.length);
  });

  it("keeps existing colours when a module is added or the list comes back in another order", () => {
    const before = buildModuleBadgeColorMap(modules.slice(0, 5));
    const after = buildModuleBadgeColorMap([
      { itemId: "module-new", createDate: "2026-12-01T00:00:00.000Z" },
      ...modules.slice(0, 5).reverse(),
    ]);
    for (const module of modules.slice(0, 5)) {
      expect(after.get(module.itemId)).toBe(before.get(module.itemId));
    }
    expect(new Set(after.values()).size).toBe(6);
  });

  it("falls back to a stable colour for a module that is not in the list", () => {
    expect(getModuleBadgeColorClass("module-1")).toBe(getModuleBadgeColorClass("module-1"));
    expect(MODULE_BADGE_PALETTE).toContain(getModuleBadgeColorClass("unknown", new Map()));
  });
});
