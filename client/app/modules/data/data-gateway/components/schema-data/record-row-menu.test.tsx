import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import {
  RecordRowMenu,
  type RowActions,
  type RowWriteState,
} from "@/modules/data/data-gateway/components/schema-data/record-row-menu";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const ROW = { ItemId: "a1", name: "Alice" };

function setup(state: RowWriteState, index = 2) {
  const actions: RowActions = {
    getState: vi.fn(() => state),
    onEdit: vi.fn(),
    onDelete: vi.fn(),
  };
  render(<RecordRowMenu row={ROW} index={index} actions={actions} />);
  return { actions, user: userEvent.setup() };
}

const trigger = (row: number) => screen.getByRole("button", { name: `Actions for row ${row}` });

describe("RecordRowMenu", () => {
  it("C18: the trigger's accessible name includes the 1-based row number", () => {
    setup({ edit: true, delete: true }, 4);
    expect(trigger(5)).toBeInTheDocument();
  });

  it("H1: the menu holds exactly Edit and Delete, both enabled, with no reason line", async () => {
    const { user, actions } = setup({ edit: true, delete: true });
    await user.click(trigger(3));
    const menu = await screen.findByRole("menu");
    const items = within(menu).getAllByRole("menuitem");
    expect(items.map((item) => item.textContent)).toEqual(["Edit", "Delete"]);
    items.forEach((item) => {
      expect(item).not.toHaveAttribute("aria-disabled");
      expect(item).not.toHaveAttribute("aria-describedby");
    });
    expect(actions.getState).toHaveBeenCalledWith(ROW);
  });

  it("calls onEdit with the row, its index and the trigger element", async () => {
    const { user, actions } = setup({ edit: true, delete: true });
    const button = trigger(3);
    await user.click(button);
    await user.click(await screen.findByRole("menuitem", { name: "Edit" }));
    expect(actions.onEdit).toHaveBeenCalledTimes(1);
    expect(actions.onEdit).toHaveBeenCalledWith(ROW, 2, button);
    expect(actions.onDelete).not.toHaveBeenCalled();
  });

  it("calls onDelete with the row, its index and the trigger element", async () => {
    const { user, actions } = setup({ edit: true, delete: true });
    const button = trigger(3);
    await user.click(button);
    await user.click(await screen.findByRole("menuitem", { name: "Delete" }));
    expect(actions.onDelete).toHaveBeenCalledTimes(1);
    expect(actions.onDelete).toHaveBeenCalledWith(ROW, 2, button);
    expect(actions.onEdit).not.toHaveBeenCalled();
  });

  it("C7/C15: both items disabled carry aria-disabled, the reason text and aria-describedby the reason", async () => {
    const reason = "This record has no ItemId.";
    const { user, actions } = setup({ edit: false, delete: false, reason });
    await user.click(trigger(3));
    const menu = await screen.findByRole("menu");
    const reasonLine = within(menu).getByText(reason);
    expect(reasonLine.id).not.toBe("");
    for (const name of ["Edit", "Delete"]) {
      const item = within(menu).getByRole("menuitem", { name });
      expect(item).toHaveAttribute("aria-disabled", "true");
      expect(item).toHaveAttribute("aria-describedby", reasonLine.id);
      await user.click(item);
    }
    expect(actions.onEdit).not.toHaveBeenCalled();
    expect(actions.onDelete).not.toHaveBeenCalled();
  });

  it("C9: only Edit is disabled when Delete stays usable, and only Edit points at the reason", async () => {
    const reason = "Loading the published schema…";
    const { user, actions } = setup({ edit: false, delete: true, reason });
    await user.click(trigger(3));
    const menu = await screen.findByRole("menu");
    const reasonLine = within(menu).getByText(reason);
    const edit = within(menu).getByRole("menuitem", { name: "Edit" });
    const del = within(menu).getByRole("menuitem", { name: "Delete" });
    expect(edit).toHaveAttribute("aria-disabled", "true");
    expect(edit).toHaveAttribute("aria-describedby", reasonLine.id);
    expect(del).not.toHaveAttribute("aria-disabled");
    expect(del).not.toHaveAttribute("aria-describedby");
    await user.click(del);
    expect(actions.onDelete).toHaveBeenCalledWith(ROW, 2, trigger(3));
  });

  it("C18: Esc closes the menu and focus goes back to the trigger", async () => {
    const { user } = setup({ edit: true, delete: true });
    await user.click(trigger(3));
    await screen.findByRole("menu");
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("menu")).not.toBeInTheDocument());
    expect(trigger(3)).toHaveFocus();
  });

  it("C18: the menu opens from the keyboard and Enter selects an item", async () => {
    const { user, actions } = setup({ edit: true, delete: true });
    trigger(3).focus();
    await user.keyboard("{Enter}");
    await screen.findByRole("menu");
    await waitFor(() => expect(screen.getByRole("menuitem", { name: "Edit" })).toHaveFocus());
    await user.keyboard("{Enter}");
    expect(actions.onEdit).toHaveBeenCalledTimes(1);
  });
});

describe("RecordRowMenu access (SPEC37 Appendix B)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <RecordRowMenu
          row={ROW}
          index={0}
          actions={{
            getState: () => ({ edit: true, delete: true }),
            onEdit: vi.fn(),
            onDelete: vi.fn(),
          }}
        />
      </WithGrants>,
    );

  it("read-records only: no row menu", () => {
    renderAs(["data-gateway::view", "data-gateway::read-records"]);
    expect(screen.queryByRole("button", { name: "Actions for row 1" })).toBeNull();
  });

  it("change-records brings it", () => {
    renderAs(["data-gateway::read-records", "data-gateway::change-records"]);
    expect(screen.getByRole("button", { name: "Actions for row 1" })).toBeInTheDocument();
  });
});
