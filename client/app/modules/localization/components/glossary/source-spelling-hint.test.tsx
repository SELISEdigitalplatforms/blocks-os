import "@/modules/localization/i18n";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";

import { GlossaryRule } from "@/modules/localization/models/glossary-meta";
import { GlossaryMatch } from "@/modules/localization/models/glossary-match";
import {
  applySourceSpellingFix,
  getSourceSpellingFixes,
  SourceSpellingHint,
} from "./source-spelling-hint";

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<Record<string, unknown>>("@seliseblocks/genesis-os")),
  useScopedPath: () => (p: string) => `/scoped/${p}`,
}));

/** A match as /Glossary/Match returns it for `surface` at `start`. */
const match = (
  itemId: string,
  name: string,
  rule: GlossaryRule,
  surface: string,
  start: number,
  status: GlossaryMatch["status"] = "approved",
): GlossaryMatch => ({
  glossary: { itemId, name, createDate: "", lastUpdateDate: "" },
  meta: { rule, caseSensitive: false, variants: [], translations: {}, forbidden: {} },
  definition: "",
  start,
  length: surface.length,
  surface,
  scope: "global",
  status,
});

const TEXT = "Open reg doc portal or the Reg-Doc Portal";
const regDoc = [
  match("g1", "RegDocPortal", "keep", "reg doc portal", 5),
  match("g1", "RegDocPortal", "keep", "Reg-Doc Portal", 27),
];

describe("getSourceSpellingFixes", () => {
  it("collects every other spelling of a term into one fix", () => {
    const [fix, ...rest] = getSourceSpellingFixes(TEXT, regDoc);
    expect(rest).toEqual([]);
    expect(fix.surface).toBe("reg doc portal");
    expect(fix.spelling).toBe("RegDocPortal");
    expect(applySourceSpellingFix(TEXT, fix)).toBe("Open RegDocPortal or the RegDocPortal");
  });

  it("ignores exact spellings, Draft terms and stale offsets", () => {
    expect(
      getSourceSpellingFixes("RegDocPortal", [
        match("g1", "RegDocPortal", "keep", "RegDocPortal", 0),
      ]),
    ).toEqual([]);
    expect(
      getSourceSpellingFixes(TEXT, [
        match("g1", "RegDocPortal", "keep", "reg doc portal", 5, "draft"),
      ]),
    ).toEqual([]);
    expect(getSourceSpellingFixes("changed text", regDoc)).toEqual([]);
  });

  it("flags letter case only for Keep terms; spacing for every rule", () => {
    expect(
      getSourceSpellingFixes("selise", [match("s", "SELISE", "keep", "selise", 0)]),
    ).toHaveLength(1);
    expect(
      getSourceSpellingFixes("workspace", [match("w", "Workspace", "translate", "workspace", 0)]),
    ).toEqual([]);
    expect(
      getSourceSpellingFixes("work space", [match("w", "Workspace", "translate", "work space", 0)]),
    ).toHaveLength(1);
  });
});

describe("SourceSpellingHint", () => {
  it("renders nothing when the source uses the glossary spelling", () => {
    const { container } = render(
      <SourceSpellingHint
        text="RegDocPortal"
        matches={[match("g1", "RegDocPortal", "keep", "RegDocPortal", 0)]}
        onReplace={vi.fn()}
      />,
    );
    expect(container.innerHTML).toBe("");
  });

  it("offers the glossary spelling and writes it into the source on Use", () => {
    const onReplace = vi.fn();
    render(<SourceSpellingHint text={TEXT} matches={regDoc} onReplace={onReplace} />);

    expect(
      screen.getByText("“reg doc portal” is spelled “RegDocPortal” in the glossary."),
    ).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Use RegDocPortal" }));
    expect(onReplace).toHaveBeenCalledWith("Open RegDocPortal or the RegDocPortal");
  });

  it("hides a line the user dismisses without changing the text", () => {
    const onReplace = vi.fn();
    render(<SourceSpellingHint text={TEXT} matches={regDoc} onReplace={onReplace} />);

    fireEvent.click(screen.getByRole("button", { name: "Keep “reg doc portal” as written" }));
    expect(screen.queryByTestId("source-spelling-hint")).toBeNull();
    expect(onReplace).not.toHaveBeenCalled();
  });

  it("shows at most three terms", () => {
    const text = "a-a b-b c-c d-d";
    const matches = ["Aa", "Bb", "Cc", "Dd"].map((name, i) =>
      match(`g${i}`, name, "keep", text.slice(i * 4, i * 4 + 3), i * 4),
    );
    render(<SourceSpellingHint text={text} matches={matches} onReplace={vi.fn()} />);
    expect(screen.getAllByRole("listitem")).toHaveLength(3);
  });
});
