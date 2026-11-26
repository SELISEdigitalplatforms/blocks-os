import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { DataTableView } from "@/modules/data/data-gateway/components/schema-data/data-table-view";
import type { RowActions } from "@/modules/data/data-gateway/components/schema-data/record-row-menu";

function renderTable(props: Parameters<typeof DataTableView>[0]) {
  return render(
    <TooltipProvider>
      <DataTableView {...props} />
    </TooltipProvider>,
  );
}

describe("DataTableView", () => {
  it("orders columns as ItemId, custom fields, then readonly fields", () => {
    renderTable({
      data: [{ CreatedDate: "2024", name: "Alice", ItemId: "1" }],
    });
    const headers = screen
      .getAllByRole("columnheader")
      .map((h) => h.textContent?.trim());
    // First header is the row-number "#"
    expect(headers[0]).toBe("#");
    expect(headers.slice(1)).toEqual(["ItemId", "name", "CreatedDate"]);
  });

  it("renders scalar values and an em dash for nullish cells", () => {
    renderTable({ data: [{ name: "Bob", note: null }] });
    expect(screen.getByText("Bob")).toBeInTheDocument();
    expect(screen.getByText("—")).toBeInTheDocument();
  });

  it("serializes object cell values to JSON", () => {
    renderTable({ data: [{ meta: { a: 1 } }] });
    expect(screen.getByText('{"a":1}')).toBeInTheDocument();
  });

  it("masks PII columns and never shows the real value", () => {
    renderTable({
      data: [{ ssn: "123-45-6789" }],
      piiFields: new Set(["ssn"]),
    });
    expect(screen.queryByText("123-45-6789")).not.toBeInTheDocument();
    const body = screen.getAllByRole("row").at(-1)!;
    expect(within(body).getByText("••••••••")).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------
// Row actions and hidden columns (Data tab record actions)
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

describe("DataTableView row actions", () => {
  beforeEach(() => {
    Object.defineProperty(window, "isSecureContext", { value: true, configurable: true });
  });

  it("C16: without rowActions renders no actions column and no row menu", () => {
    renderTable({ data: rows });
    const headers = screen.getAllByRole("columnheader").map((h) => h.textContent?.trim());
    expect(headers).toEqual(["#", "ItemId", "name"]);
    expect(screen.queryByRole("button", { name: /Actions for row/ })).not.toBeInTheDocument();
    expect(screen.queryByText("Actions")).not.toBeInTheDocument();
  });

  it("H1: puts an actions column with an sr-only header right after # and one menu button per row", () => {
    renderTable({ data: rows, rowActions: rowActions() });
    const headers = screen.getAllByRole("columnheader");
    expect(headers.map((h) => h.textContent?.trim())).toEqual(["#", "Actions", "ItemId", "name"]);
    const label = within(headers[1]).getByText("Actions");
    expect(label).toHaveClass("sr-only");

    const bodyRows = screen.getAllByRole("row").slice(1);
    expect(bodyRows).toHaveLength(2);
    bodyRows.forEach((row, index) => {
      const cells = within(row).getAllByRole("cell");
      expect(cells[0]).toHaveTextContent(String(index + 1));
      expect(within(cells[1]).getByRole("button", { name: `Actions for row ${index + 1}` })).toBeInTheDocument();
    });
    expect(screen.getAllByRole("button", { name: /Actions for row/ })).toHaveLength(2);
  });

  it("H1: each row's menu holds exactly Edit and Delete and reports that row", async () => {
    const user = userEvent.setup();
    const actions = rowActions();
    renderTable({ data: rows, rowActions: actions });
    const trigger = screen.getByRole("button", { name: "Actions for row 2" });
    await user.click(trigger);
    const items = await screen.findAllByRole("menuitem");
    expect(items.map((item) => item.textContent)).toEqual(["Edit", "Delete"]);
    await user.click(screen.getByRole("menuitem", { name: "Delete" }));
    expect(actions.onDelete).toHaveBeenCalledWith(rows[1], 1, trigger);
    expect(actions.getState).toHaveBeenCalledWith(rows[1]);
  });

  it("H12: hiddenColumns hides ItemId as a column but the menu still gets the full row", async () => {
    const user = userEvent.setup();
    const actions = rowActions();
    renderTable({ data: rows, rowActions: actions, hiddenColumns: new Set(["ItemId"]) });
    const headers = screen.getAllByRole("columnheader").map((h) => h.textContent?.trim());
    expect(headers).toEqual(["#", "Actions", "name"]);
    expect(screen.queryByText("a1")).not.toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Actions for row 1" }));
    await user.click(await screen.findByRole("menuitem", { name: "Edit" }));
    expect(actions.onEdit).toHaveBeenCalledWith(rows[0], 0, expect.any(HTMLButtonElement));
  });

  it("C16: a single click on a cell's copy control still copies the cell value", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    renderTable({ data: [{ ItemId: "a1", name: "Alice" }], rowActions: rowActions() });
    const nameCell = screen.getByText("Alice").closest("td")!;
    fireEvent.click(within(nameCell).getByRole("button", { name: "Copy" }));
    await waitFor(() => expect(writeText).toHaveBeenCalledWith("Alice"));
    expect(writeText).toHaveBeenCalledTimes(1);
  });
});
