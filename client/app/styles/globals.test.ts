import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, join } from "node:path";
import { beforeAll, describe, expect, it } from "vitest";

// os#614 (spec of os#656 §6.1.2): red text has its own theme colour, `--destructive-text`, so that it can be read in
// the dark theme, while red backgrounds, borders, rings and lines keep `--destructive`. The key that splits them,
// `--text-color-destructive`, is a Tailwind convention that could change in an upgrade without a build error, so
// this test compiles the real style sheet with the installed `tailwindcss` package and reads the generated rules.

const require = createRequire(import.meta.url);
const stylesDir = __dirname;
const source = readFileSync(join(stylesDir, "globals.css"), "utf8");

type Tailwind = {
  compile: (
    css: string,
    options: {
      base: string;
      loadStylesheet: (
        id: string,
        base: string,
      ) => Promise<{ path: string; base: string; content: string }>;
      loadModule: (
        id: string,
        base: string,
      ) => Promise<{ path: string; base: string; module: unknown }>;
    },
  ) => Promise<{ build: (candidates: string[]) => string }>;
};

const compileGlobals = async (candidates: string[]) => {
  const tailwind = require("tailwindcss") as Tailwind;
  const compiler = await tailwind.compile(source, {
    base: stylesDir,
    loadStylesheet: async (id, base) => {
      const file = id === "tailwindcss" ? require.resolve("tailwindcss/index.css") : join(base, id);
      return { path: file, base: dirname(file), content: readFileSync(file, "utf8") };
    },
    loadModule: async (id, base) => ({ path: id, base, module: require(id) as unknown }),
  });
  return compiler.build(candidates);
};

const TEXT_CLASSES = [
  "text-destructive",
  "text-destructive/90",
  "hover:text-destructive",
  "focus:text-destructive",
];
const OTHER_CLASSES = [
  "bg-destructive",
  "bg-destructive/10",
  "border-destructive",
  "ring-destructive",
  "stroke-destructive",
];

// The body of the first rule whose selector is exactly `selector` (after unescaping), e.g. `.text-destructive/90`.
const ruleBody = (css: string, selector: string): string => {
  let at = 0;
  while (at < css.length) {
    const open = css.indexOf("{", at);
    if (open < 0) break;
    const head = css
      .slice(css.lastIndexOf("\n", open) + 1, open)
      .trim()
      .replaceAll("\\", "");
    const close = css.indexOf("}", open);
    if (head === selector) return css.slice(open + 1, close);
    at = open + 1;
  }
  throw new Error(`no rule for ${selector}`);
};

const selectorOf = (candidate: string) => {
  if (candidate.startsWith("hover:")) return `.${candidate}:hover`;
  if (candidate.startsWith("focus:")) return `.${candidate}:focus`;
  return `.${candidate}`;
};

// Theme keys (`--color-*`, `--text-color-*`) as the compiled `@theme` emits them.
const themeValues = (css: string) => {
  const values = new Map<string, string>();
  for (const line of css.split("\n")) {
    const match = /^\s*(--(?:text-)?color-destructive[\w-]*):\s*(.+);\s*$/.exec(line);
    if (match && !values.has(match[1])) values.set(match[1], match[2]);
  }
  return values;
};

// A rule body with the theme keys replaced by their values, e.g. `color: hsl(var(--destructive-text));`.
const resolved = (body: string, theme: Map<string, string>) =>
  body.replaceAll(
    /var\((--(?:text-)?color-[\w-]+)\)/g,
    (whole, key: string) => theme.get(key) ?? whole,
  );

// `--name: h s% l%;` of one block of globals.css (`:root {` or `:root[class~="dark"] {`).
const block = (selector: string) => {
  const start = source.indexOf(`${selector} {`);
  if (start < 0) throw new Error(`no ${selector} block`);
  return source.slice(start, source.indexOf("}", start));
};
const hslOf = (cssBlock: string, name: string): [number, number, number] => {
  const declaration = `--${name}:`;
  const at = cssBlock.indexOf(declaration);
  if (at < 0) throw new Error(`no --${name}`);
  const value = cssBlock.slice(at + declaration.length, cssBlock.indexOf(";", at)).trim();
  const [h, s, l] = value.split(/\s+/).map((part) => Number.parseFloat(part));
  return [h, s, l];
};

type Rgb = [number, number, number];
const hslToRgb = ([h, s, l]: [number, number, number]): Rgb => {
  const saturation = s / 100;
  const lightness = l / 100;
  const chroma = saturation * Math.min(lightness, 1 - lightness);
  const channel = (n: number) => {
    const k = (n + h / 30) % 12;
    return lightness - chroma * Math.max(-1, Math.min(k - 3, 9 - k, 1));
  };
  return [channel(0), channel(8), channel(4)];
};
const toLinear = (value: number) =>
  value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
const luminance = (rgb: Rgb) => {
  const [red, green, blue] = rgb.map(toLinear);
  return 0.2126 * red + 0.7152 * green + 0.0722 * blue;
};
const contrast = (first: Rgb, second: Rgb) => {
  const [high, low] = [luminance(first), luminance(second)].sort((a, b) => b - a);
  return (high + 0.05) / (low + 0.05);
};
// `bg-destructive/10` over a solid background, mixed in sRGB like the generated fallback.
const tint = (colour: Rgb, share: number, over: Rgb): Rgb =>
  colour.map((value, index) => value * share + over[index] * (1 - share)) as Rgb;

describe("globals.css: red text and red backgrounds (os#614)", () => {
  let css = "";
  let theme = new Map<string, string>();

  beforeAll(async () => {
    css = await compileGlobals([...TEXT_CLASSES, ...OTHER_CLASSES]);
    theme = themeValues(css);
  });

  it.each(TEXT_CLASSES)("%s uses --destructive-text", (candidate) => {
    const body = resolved(ruleBody(css, selectorOf(candidate)), theme);
    expect(body).toContain("var(--destructive-text)");
    expect(body).not.toContain("var(--destructive)");
  });

  it.each(OTHER_CLASSES)("%s keeps --destructive", (candidate) => {
    const body = resolved(ruleBody(css, selectorOf(candidate)), theme);
    expect(body).toContain("var(--destructive)");
    expect(body).not.toContain("--destructive-text");
  });

  it("keeps the red text of the light theme as it was", () => {
    const light = block(":root");
    expect(hslOf(light, "destructive-text")).toEqual(hslOf(light, "destructive"));
  });

  describe("dark theme", () => {
    const dark = block(':root[class~="dark"]');
    const text = () => hslToRgb(hslOf(dark, "destructive-text"));
    const background = () => hslToRgb(hslOf(dark, "background"));
    const accent = () => hslToRgb(hslOf(dark, "accent"));
    const red = () => hslToRgb(hslOf(dark, "destructive"));

    it.each(["background", "card", "popover", "muted", "accent"])(
      "red text has a contrast of at least 4.5 on --%s",
      (surface) => {
        expect(contrast(text(), hslToRgb(hslOf(dark, surface)))).toBeGreaterThanOrEqual(4.5);
      },
    );

    it("red text has a contrast of at least 4.5 on a light red tint over the page and a highlighted item", () => {
      expect(contrast(text(), tint(red(), 0.1, background()))).toBeGreaterThanOrEqual(4.5);
      expect(contrast(text(), tint(red(), 0.1, accent()))).toBeGreaterThanOrEqual(4.5);
    });
  });
});
