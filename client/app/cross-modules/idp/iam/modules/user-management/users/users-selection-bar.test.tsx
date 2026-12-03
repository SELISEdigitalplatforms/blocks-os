import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";

import { UsersSelectionBanner } from "./users-selection-bar";

const renderBanner = (pageSelectedCount: number) =>
  render(
    <UsersSelectionBanner
      pageSelectedCount={pageSelectedCount}
      matchedTotal={40}
      isAllMatchingSelected={false}
      onSelectAllMatching={vi.fn()}
      onSelectPageOnly={vi.fn()}
      onClearSelection={vi.fn()}
    />,
  );

describe("UsersSelectionBanner page-selected sentence (issue 32)", () => {
  it("H10: uses the singular form when one user on the page is selected", () => {
    renderBanner(1);
    expect(screen.getByText("1 user on this page is selected.")).toBeTruthy();
  });

  it("keeps the existing plural sentence for several users", () => {
    renderBanner(10);
    expect(screen.getByText("All 10 users on this page are selected.")).toBeTruthy();
  });
});
