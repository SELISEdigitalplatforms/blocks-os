import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { DataListView } from "@/modules/data/data-gateway/components/schema-data/data-list-view";
import type { RowActions } from "@/modules/data/data-gateway/components/schema-data/record-row-menu";

describe("DataListView", () => {
  it("renders each record's keys and scalar values", () => {
    render(<DataListView data={[{ name: "Alice", active: true }]} />);
    expect(screen.getByText("#1")).toBeInTheDocument();
    expect(screen.getByText("name")).toBeInTheDocument();
    expect(screen.getByText("Alice")).toBeInTheDocument();
    // boolean rendered as text
    expect(screen.getByText("true")).toBeInTheDocument();
  });

  it("masks top-level PII fields", () => {
    render(
      <TooltipProvider>
        <DataListView
          data={[{ email: "secret@example.com" }]}
          piiFields={new Set(["email"])}
        />
      </TooltipProvider>,
    );
    expect(screen.queryByText("secret@example.com")).not.toBeInTheDocument();
    expect(screen.getByText("••••••••")).toBeInTheDocument();
  });

  it("expands nested arrays on click", async () => {
    const user = userEvent.setup();
    render(<DataListView data={[{ tags: ["a", "b", "c"] }]} />);

    // Collapsed by default: shows the count summary
    const toggle = screen.getByRole("button", { name: /Array/ });
    expect(screen.getByText("3 items")).toBeInTheDocument();

    await user.click(toggle);
    expect(screen.getByText("a")).toBeInTheDocument();
    expect(screen.getByText("b")).toBeInTheDocument();
  });

  it("renders null for nullish values", () => {
    render(<DataListView data={[{ maybe: null }]} />);
    expect(screen.getByText("null")).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------
// Row actions, hidden columns and the keyed plural (Data tab record actions)
// ---------------------------------------------------------------------------

function rowActions(): RowActions {
  return {
    getState: vi.fn(() => ({ edit: true, delete: true })),
    onEdit: vi.fn(),
    onDelete: vi.fn(),
  };
}

const rows = [
  { ItemId: "a1", name: "Alice" },
  { ItemId: "b2", name: "Bob" },
];

/** The card that holds the given "#n" badge. */
const card = (badge: string) => screen.getByText(badge).closest(".rounded-lg") as HTMLElement;

describe("DataListView row actions", () => {
  it("C16: without rowActions renders no row menu, only the copy button per card", () => {
    render(<DataListView data={rows} />);
    expect(screen.queryByRole("button", { name: /Actions for row/ })).not.toBeInTheDocument();
    expect(within(card("#1")).getAllByRole("button")).toHaveLength(1);
  });

  it("H2: renders a menu button in each card header, left of the copy button", async () => {
    const user = userEvent.setup();
    const actions = rowActions();
    render(<DataListView data={rows} rowActions={actions} />);
    expect(screen.getAllByRole("button", { name: /Actions for row/ })).toHaveLength(2);

    const second = card("#2");
    const buttons = within(second).getAllByRole("button");
    expect(buttons[0]).toHaveAccessibleName("Actions for row 2");
    expect(buttons[1]).toHaveAccessibleName("Copy");

    await user.click(buttons[0]);
    const items = await screen.findAllByRole("menuitem");
    expect(items.map((item) => item.textContent)).toEqual(["Edit", "Delete"]);
    await user.click(screen.getByRole("menuitem", { name: "Edit" }));
    expect(actions.onEdit).toHaveBeenCalledWith(rows[1], 1, buttons[0]);
  });

  it("H12: hiddenColumns hides ItemId as a list entry while the menu gets the full row", async () => {
    const user = userEvent.setup();
    const actions = rowActions();
    render(<DataListView data={rows} rowActions={actions} hiddenColumns={new Set(["ItemId"])} />);
    expect(screen.queryByText("ItemId")).not.toBeInTheDocument();
    expect(screen.queryByText("a1")).not.toBeInTheDocument();
    expect(screen.getByText("Alice")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Actions for row 1" }));
    await user.click(await screen.findByRole("menuitem", { name: "Delete" }));
    expect(actions.onDelete).toHaveBeenCalledWith(rows[0], 0, expect.any(HTMLButtonElement));
  });

  it("shows ItemId as a list entry when nothing is hidden", () => {
    render(<DataListView data={rows} hiddenColumns={new Set()} />);
    expect(screen.getAllByText("ItemId")).toHaveLength(2);
    expect(screen.getByText("a1")).toBeInTheDocument();
  });

  it("C17: the nested count uses the keyed singular and plural", () => {
    render(<DataListView data={[{ one: ["a"], many: ["a", "b", "c"], obj: { k: 1 } }]} />);
    expect(screen.getAllByText("1 item")).toHaveLength(2);
    expect(screen.getByText("3 items")).toBeInTheDocument();
  });
});
