import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";

const css = readFileSync(join(__dirname, "settings-editor.css"), "utf8");

function rule(selector: string): string {
  const start = css.indexOf(`\n${selector} {`);
  expect(start).toBeGreaterThanOrEqual(0);
  return css.slice(start, css.indexOf("}", start));
}

describe("settings-editor.css button rules", () => {
  it("SeBtn_KeepsItsLabelOnOneLine_AndNeverShrinks", () => {
    const body = rule(".se-btn");
    expect(body).toContain("white-space: nowrap");
    expect(body).toContain("flex-shrink: 0");
  });

  it("SeBtnDisabled_StaysLegible", () => {
    const opacity = Number(/opacity:\s*([\d.]+)/.exec(rule(".se-btn:disabled"))?.[1]);
    expect(opacity).toBeGreaterThanOrEqual(0.6);
  });

  it("SeRow_LetsInputsShrinkAndWrapInsteadOfSqueezingButtons", () => {
    expect(rule(".se-row")).toContain("flex-wrap: wrap");
  });
});
