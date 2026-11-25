import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { MODULE_BADGE_PALETTE, getModuleBadgeColorClass } from "./module-badge";

const css = readFileSync(join(__dirname, "../../../styles/globals.css"), "utf8");

const themeHex = (token: string): string => {
  const match = new RegExp(`--color-${token}:\\s*(#[0-9a-fA-F]{6})`).exec(css);
  if (!match) throw new Error(`--color-${token} is not a hex colour in globals.css`);
  return match[1];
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
const token = (classes: string, utility: "bg" | "text", dark: boolean) => {
  const match = new RegExp(`(?:^|\\s)${dark ? "dark:" : ""}${utility}-([a-z]+-\\d+)`).exec(classes);
  if (!match) throw new Error(`no ${dark ? "dark:" : ""}${utility}- class in "${classes}"`);
  return match[1];
};

describe("module badge palette", () => {
  for (const dark of [false, true]) {
    const mode = dark ? "dark" : "light";

    it(`text meets WCAG AA with room to spare in ${mode} mode`, () => {
      for (const classes of MODULE_BADGE_PALETTE) {
        const ratio = contrast(
          themeHex(token(classes, "bg", dark)),
          themeHex(token(classes, "text", dark)),
        );
        expect(ratio, classes).toBeGreaterThanOrEqual(6);
      }
    });

    it(`fills and text colours are clearly different from each other in ${mode} mode`, () => {
      for (const utility of ["bg", "text"] as const) {
        const colours = MODULE_BADGE_PALETTE.map((classes) => themeHex(token(classes, utility, dark)));
        for (let i = 0; i < colours.length; i++) {
          for (let j = i + 1; j < colours.length; j++) {
            expect(distance(colours[i], colours[j])).toBeGreaterThanOrEqual(0.03);
          }
        }
      }
    });
  }

  it("gives a module the same colour every time", () => {
    expect(getModuleBadgeColorClass("module-1")).toBe(getModuleBadgeColorClass("module-1"));
  });

  it("spreads module ids across the whole palette", () => {
    const used = new Set(
      Array.from({ length: 500 }, (_, index) => getModuleBadgeColorClass(`module-${index}`)),
    );
    expect(used.size).toBe(MODULE_BADGE_PALETTE.length);
  });
});
