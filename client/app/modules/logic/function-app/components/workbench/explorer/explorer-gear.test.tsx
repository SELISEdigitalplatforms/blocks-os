import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const files = ["functions/create-order.ts", "middleware/auth.ts", "lib/helpers.ts"].map((path) => ({ path, status: "unchanged" as const, size: 1 }));
vi.mock("@/modules/logic/function-app/components/workbench/explorer/use-explorer-actions", () => ({
  useExplorerActions: () => ({ workspace: workspaceFixture({ files }), create: vi.fn(), rename: vi.fn(), remove: vi.fn(), isBusy: false }),
}));

import { ExplorerView } from "@/modules/logic/function-app/components/workbench/explorer/explorer-view";
import { registerCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";

const ORDER_FILE = "create-order.ts";

describe("Explorer settings gear", () => {
  const open = vi.fn();
  let remove: () => void;
  beforeEach(() => {
    open.mockClear();
    remove = registerCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, open);
  });
  afterEach(() => remove());

  const rowOf = (name: string) => screen.getByText(name).closest(".wb-row") as HTMLElement;

  it("AFunctionRowHasAGear_ThatOpensThatFunction", () => {
    renderWithProviders(<ExplorerView />);

    fireEvent.click(within(rowOf(ORDER_FILE)).getByRole("button", { name: "Settings of create-order" }));

    expect(open).toHaveBeenCalledWith("functions/create-order.ts");
  });

  it("LibFilesHaveNoGear_MiddlewareKeepsItsOwnHoverGear", () => {
    renderWithProviders(<ExplorerView />);

    expect(within(rowOf("helpers.ts")).queryByRole("button", { name: /settings/i })).not.toBeInTheDocument();
    fireEvent.click(within(rowOf("auth.ts")).getByRole("button", { name: "Open settings" }));
    expect(open).toHaveBeenCalledWith("middleware/auth.ts");
  });

  it("TheGearShowsOnTheSelectedRow", () => {
    renderWithProviders(<ExplorerView />);
    const row = rowOf(ORDER_FILE);

    fireEvent.click(within(row).getByText(ORDER_FILE));

    expect(row).toHaveAttribute("data-selected", "true");
  });
});
