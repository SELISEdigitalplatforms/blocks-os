import { describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { ReviewFileCard } from "@/modules/logic/function-app/components/project-transfer/review-file-card";
import type { IImportFile } from "@/modules/logic/function-app/components/project-transfer/transfer.types";

describe("ReviewFileCard", () => {
  it("keeps its full height in the scrolling file list, however many files there are", () => {
    const file: IImportFile = {
      path: "src/index.ts",
      status: "changed",
      additions: 1,
      deletions: 1,
      conflict: false,
    };
    const { container } = renderWithProviders(
      <ReviewFileCard
        previewId="p1"
        file={file}
        projectName="Demo"
        included
        viewed={false}
        resolution={undefined}
        removeOnlyHere={false}
        defaultOpen={false}
        onInclude={vi.fn()}
        onViewed={vi.fn()}
        onResolve={vi.fn()}
      />,
    );

    // The list is a flex column that scrolls; a card that may shrink is squeezed and clips its diff lines.
    expect(container.querySelector("article")).toHaveClass("shrink-0");
  });
});
