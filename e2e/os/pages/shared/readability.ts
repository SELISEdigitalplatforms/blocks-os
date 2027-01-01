import { expect, type Locator, type Page } from "@playwright/test";

/**
 * Text contrast and dialog fit for os#656 (stories os#614 and os#640, spec §10).
 *
 * Colours are read through a canvas pixel, because a browser may report a computed colour in
 * another format (for example `oklab(...)` or `color(srgb ...)`). The background is the nearest
 * ancestor with a background colour, with every partly transparent layer above it blended in.
 */

type Rgba = [number, number, number, number];

export interface TextContrast {
  text: string;
  background: string;
  ratio: number;
}

/** Contrast of an element's text colour against the background it stands on. */
export async function textContrast(element: Locator): Promise<TextContrast> {
  return element.evaluate((node) => {
    const canvas = document.createElement("canvas");
    canvas.width = 1;
    canvas.height = 1;
    const context = canvas.getContext("2d", { willReadFrequently: true });
    if (!context) throw new Error("no 2d canvas");
    const toRgba = (colour: string): Rgba => {
      context.clearRect(0, 0, 1, 1);
      context.fillStyle = "#000";
      context.fillStyle = colour;
      context.fillRect(0, 0, 1, 1);
      const [r, g, b, a] = context.getImageData(0, 0, 1, 1).data;
      return [r, g, b, a / 255];
    };
    const over = (top: Rgba, bottom: Rgba): Rgba => [
      top[0] * top[3] + bottom[0] * (1 - top[3]),
      top[1] * top[3] + bottom[1] * (1 - top[3]),
      top[2] * top[3] + bottom[2] * (1 - top[3]),
      1,
    ];
    const layers: Rgba[] = [];
    for (let at: Element | null = node; at; at = at.parentElement) {
      const layer = toRgba(getComputedStyle(at).backgroundColor);
      if (layer[3] === 0) continue;
      layers.push(layer);
      if (layer[3] === 1) break;
    }
    let background: Rgba = [255, 255, 255, 1];
    for (let index = layers.length - 1; index >= 0; index--) {
      background = over(layers[index], background);
    }
    const text = over(toRgba(getComputedStyle(node).color), background);
    const channel = (value: number) => {
      const share = value / 255;
      return share <= 0.04045 ? share / 12.92 : ((share + 0.055) / 1.055) ** 2.4;
    };
    const luminance = ([r, g, b]: Rgba) =>
      0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
    const [high, low] = [luminance(text), luminance(background)].sort((a, b) => b - a);
    const css = ([r, g, b]: Rgba) => `rgb(${Math.round(r)}, ${Math.round(g)}, ${Math.round(b)})`;
    return { text: css(text), background: css(background), ratio: (high + 0.05) / (low + 0.05) };
  });
}

/** Fails unless the element's text has a contrast of at least 4.5 to 1 (WCAG AA). */
export async function expectReadable(element: Locator, what: string) {
  await expect(element).toBeVisible();
  const measured = await textContrast(element);
  expect(
    measured.ratio,
    `${what}: ${measured.text} on ${measured.background} = ${measured.ratio.toFixed(2)} to 1`,
  ).toBeGreaterThanOrEqual(4.5);
}

/**
 * "Inside the dialog" (spec §10): the dialog has no sideways scroll, and every text and button
 * in it lies between the left and right edges of the dialog's content area.
 */
export async function expectEverythingInsideDialog(dialog: Locator, what: string) {
  await expect(dialog).toBeVisible();
  const outside = await dialog.evaluate((box) => {
    const style = getComputedStyle(box);
    const frame = box.getBoundingClientRect();
    const left =
      frame.left + Number.parseFloat(style.borderLeftWidth) + Number.parseFloat(style.paddingLeft);
    const right =
      frame.right -
      Number.parseFloat(style.borderRightWidth) -
      Number.parseFloat(style.paddingRight);
    const problems: string[] = [];
    if (box.scrollWidth > box.clientWidth + 1) {
      problems.push(`the dialog scrolls sideways (${box.scrollWidth} > ${box.clientWidth})`);
    }
    const items = Array.from(
      box.querySelectorAll("h1, h2, h3, p, label, button, li, span, textarea, input"),
    );
    for (const item of items) {
      const rect = item.getBoundingClientRect();
      if (rect.width === 0 || rect.height === 0) continue;
      // The close cross sits in the padding by design.
      if (item.closest("button")?.querySelector(".sr-only")?.textContent === "Close") continue;
      if (rect.left < left - 0.5 || rect.right > right + 0.5) {
        const text = (item.textContent ?? "").trim().slice(0, 40);
        problems.push(
          `"${text}" spans ${Math.round(rect.left)}..${Math.round(rect.right)} px, content ${Math.round(left)}..${Math.round(right)} px`,
        );
      }
    }
    return problems;
  });
  expect(outside, `${what}: everything inside the dialog`).toEqual([]);
}

/** A name of 61 letters (spec §4.2, H12). */
export const LONG_LAST_NAME = "Wolfeschlegelsteinhausenbergerdorffvoralternwarengewissenhaft";

/** An address whose part before the "@" has 55 characters (spec §10, H12). */
export const LONG_EMAIL = "e2e.long.address.for.dialog.fit.checks.on.phones.abcdef@example.com";

/** Leaves the page in the light theme, as spec §10 asks at the end of every dark step. */
export async function resetToLightTheme(page: Page) {
  await page.emulateMedia({ colorScheme: "light" });
  await page.evaluate(() => document.documentElement.classList.remove("dark"));
}
