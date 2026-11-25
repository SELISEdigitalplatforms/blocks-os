import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { ImportSteps } from "@/components/import-review";

describe("ImportSteps", () => {
  it("shows the three steps with the current one marked, text from os.import-review (H1, H10)", () => {
    render(<ImportSteps current={1} />);

    const list = screen.getByRole("list", { name: "Import steps" });
    const items = list.querySelectorAll("li");
    expect([...items].map((item) => item.textContent)).toEqual([
      "Choose file",
      "2Review changes",
      "3Done",
    ]);
    expect(items[0]).not.toHaveAttribute("aria-current");
    expect(items[1]).toHaveAttribute("aria-current", "step");
    // A finished step shows a check instead of its number.
    expect(items[0].querySelector("svg")).not.toBeNull();
  });

  it("marks Choose file current on step 0", () => {
    render(<ImportSteps current={0} />);
    expect(screen.getByText("Choose file").closest("li")).toHaveAttribute("aria-current", "step");
  });
});
