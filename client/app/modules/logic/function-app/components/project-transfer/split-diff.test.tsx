import { describe, expect, it } from "vitest";
import { screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { SplitDiff } from "@/modules/logic/function-app/components/project-transfer/split-diff";

/** Light-only palette shades: under dark-mode text they make changed lines unreadable. */
const LIGHT_ONLY = /\bbg-(red|emerald|green)-50\b/;

describe("SplitDiff", () => {
  it("marks changed lines with theme colours that follow dark mode", () => {
    const { container } = renderWithProviders(
      <SplitDiff before={"a\nold\nc"} after={"a\nnew\nc\nadded"} />,
    );

    expect(screen.getByText("old")).toHaveClass("bg-error/10");
    expect(screen.getByText("new")).toHaveClass("bg-success/10");
    expect(screen.getByText("added")).toHaveClass("bg-success/10");
    for (const element of container.querySelectorAll("[class]")) {
      expect(element.getAttribute("class")).not.toMatch(LIGHT_ONLY);
    }
  });

  it("shows a new file in one column", () => {
    const { container } = renderWithProviders(<SplitDiff before={null} after={"a\nb"} />);

    expect(screen.getByText("@@ -0,0 +1,2 @@")).toHaveClass("col-span-2");
    expect(screen.getByText("a")).toHaveClass("bg-success/10");
    expect(container.querySelectorAll(".border-l")).toHaveLength(0);
  });
});
