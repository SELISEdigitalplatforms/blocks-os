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
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import {
  registerCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";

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

  it("OpensWithPlaygroundAndHistory_AndNoMoveCodeGroupWhenNoFeatureOffersIt", async () => {
    show();
    await open();

    expect(await screen.findByRole("menuitem", { name: /Playground/ })).toHaveAttribute(
      "href",
      "/p/functions/-/playground",
    );
    expect(screen.getByText("Call a function with a real request")).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: /History/ })).toBeInTheDocument();
    expect(screen.getByText("Test and versions")).toBeInTheDocument();
    expect(screen.queryByText("Move code")).not.toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: /Import/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: /Export/ })).not.toBeInTheDocument();
  });

  it("History_RunsTheShowViewCommandForSourceControl", async () => {
    const run = vi.fn();
    removers.push(registerCommand(WORKBENCH_COMMANDS.SHOW_VIEW, run));
    show();
    const user = await open();

    await user.click(await screen.findByRole("menuitem", { name: /History/ }));

    expect(run).toHaveBeenCalledWith("scm");
  });

  it("MoveCode_ShowsImportAndExport_WhenFeaturesRegisterThem_AndEachRunsItsCommand", async () => {
    const importRun = vi.fn();
    const exportRun = vi.fn();
    removers.push(
      registerCommand(WORKBENCH_COMMANDS.IMPORT, importRun),
      registerCommand(WORKBENCH_COMMANDS.EXPORT, exportRun),
    );
    show();
    const user = await open();

    expect(await screen.findByText("Move code")).toBeInTheDocument();
    expect(screen.getByText("From a zip")).toBeInTheDocument();
    expect(screen.getByText("Download this project as a zip")).toBeInTheDocument();
    await user.click(screen.getByRole("menuitem", { name: /Import/ }));
    expect(importRun).toHaveBeenCalledTimes(1);

    await open();
    await user.click(await screen.findByRole("menuitem", { name: /Export/ }));
    expect(exportRun).toHaveBeenCalledTimes(1);
  });

  it("MoveCode_ShowsOnlyTheCommandsThatAreRegistered", async () => {
    removers.push(registerCommand(WORKBENCH_COMMANDS.EXPORT, vi.fn()));
    show();
    await open();

    expect(await screen.findByRole("menuitem", { name: /Export/ })).toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: /Import/ })).not.toBeInTheDocument();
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

describe("MoreMenu access (SPEC37 H13)", () => {
  const removers: Array<() => void> = [];
  afterEach(() => {
    removers.splice(0).forEach((remove) => remove());
  });

  it("view only: no Import or Export even when features offer them", async () => {
    removers.push(registerCommand(WORKBENCH_COMMANDS.IMPORT, vi.fn()));
    removers.push(registerCommand(WORKBENCH_COMMANDS.EXPORT, vi.fn()));
    renderWithProviders(
      <WithGrants grants={["functions::view"]}>
        <MemoryRouter>
          <MoreMenu />
        </MemoryRouter>
      </WithGrants>,
    );
    await open();
    expect(await screen.findByRole("menuitem", { name: /History/ })).toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: /Import/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: /Export/ })).not.toBeInTheDocument();
  });
});
