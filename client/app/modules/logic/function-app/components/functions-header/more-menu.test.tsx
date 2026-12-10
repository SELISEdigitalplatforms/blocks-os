import { afterEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => `/p/${path}`,
}));

import { MoreMenu } from "@/modules/logic/function-app/components/functions-header/more-menu";
import { registerCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";

const show = () =>
  renderWithProviders(
    <MemoryRouter>
      <MoreMenu />
    </MemoryRouter>,
  );

const open = async () => {
  const user = userEvent.setup();
  await user.click(screen.getByRole("button", { name: /More/ }));
  return user;
};

describe("MoreMenu", () => {
  const removers: Array<() => void> = [];
  afterEach(() => {
    removers.splice(0).forEach((remove) => remove());
  });

  it("OpensWithPlaygroundAndHistory_AndNoImportGroupWhenNoFeatureOffersIt", async () => {
    show();
    await open();

    expect(await screen.findByRole("menuitem", { name: /Playground/ })).toHaveAttribute("href", "/p/functions/-/playground");
    expect(screen.getByText("Call a function with a real request")).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: /History/ })).toBeInTheDocument();
    expect(screen.getByText("Test and versions")).toBeInTheDocument();
    expect(screen.queryByText("Bring code in")).not.toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: /Import/ })).not.toBeInTheDocument();
  });

  it("History_RunsTheShowViewCommandForSourceControl", async () => {
    const run = vi.fn();
    removers.push(registerCommand(WORKBENCH_COMMANDS.SHOW_VIEW, run));
    show();
    const user = await open();

    await user.click(await screen.findByRole("menuitem", { name: /History/ }));

    expect(run).toHaveBeenCalledWith("scm");
  });

  it("ImportShowsOnlyWhenAFeatureRegistersIt", async () => {
    const run = vi.fn();
    removers.push(registerCommand(WORKBENCH_COMMANDS.IMPORT, run));
    show();
    const user = await open();

    expect(await screen.findByText("Bring code in")).toBeInTheDocument();
    await user.click(screen.getByRole("menuitem", { name: /Import/ }));
    expect(run).toHaveBeenCalledTimes(1);
  });

  it("ArrowsAndEnterPick_EscapeClosesAndFocusReturnsToTheButton", async () => {
    const run = vi.fn();
    removers.push(registerCommand(WORKBENCH_COMMANDS.SHOW_VIEW, run));
    show();
    const user = await open();
    await screen.findByRole("menu");

    await user.keyboard("{ArrowDown}{ArrowDown}{Enter}");
    await waitFor(() => expect(run).toHaveBeenCalled());

    await user.click(screen.getByRole("button", { name: /More/ }));
    await screen.findByRole("menu");
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("menu")).not.toBeInTheDocument());
    expect(screen.getByRole("button", { name: /More/ })).toHaveFocus();
  });

  it("ClickOutsideCloses", async () => {
    show();
    await open();
    await screen.findByRole("menu");

    fireEvent.pointerDown(document.body);

    await waitFor(() => expect(screen.queryByRole("menu")).not.toBeInTheDocument());
  });
});
