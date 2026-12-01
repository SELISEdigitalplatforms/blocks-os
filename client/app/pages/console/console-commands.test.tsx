import { fireEvent, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { MemoryRouter } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { ConsoleCommands } from "./console-commands";
import type { IProject, IProjectGroup } from "./console-models";

const h = vi.hoisted(() => ({
  groups: [] as IProjectGroup[],
  navigate: vi.fn(),
  setTheme: vi.fn(),
  toggleCity: vi.fn(),
}));
vi.mock("react-router", async (original) => ({
  ...(await original<typeof import("react-router")>()),
  useNavigate: () => h.navigate,
}));
vi.mock("@seliseblocks/genesis-os/hooks", async (original) => ({
  ...(await original<typeof import("@seliseblocks/genesis-os/hooks")>()),
  useGetProjects: () => ({ data: h.groups }),
  useTheme: () => ({ theme: "light", setTheme: h.setTheme }),
}));

const environment = (itemId: string, name: string, stage: string, isDisabled = false) =>
  ({
    itemId,
    name,
    environment: stage,
    tenantGroupId: "group-1",
    tenantId: itemId,
    isDisabled,
    lastUpdatedDate: "2026-11-01T00:00:00Z",
    applications: [],
  }) as unknown as IProject;

function Harness() {
  const [open, setOpen] = useState(true);
  return (
    <>
      <button type="button" onClick={() => setOpen(true)}>
        Open commands
      </button>
      <ConsoleCommands
        open={open}
        onOpenChange={setOpen}
        showCity={false}
        onToggleCity={h.toggleCity}
      />
    </>
  );
}
const showPalette = () =>
  render(
    <MemoryRouter initialEntries={["/app/console"]}>
      <Harness />
    </MemoryRouter>,
  );
const row = (name: string) => screen.getByText(name, { exact: true }).closest("[cmdk-item]")!;

describe("Console command palette", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    localStorage.clear();
    h.groups = [
      {
        tenantGroupId: "group-1",
        isShared: false,
        nonSharedProject: [],
        projects: [
          environment("dev-1", "Customer Portal", "dev"),
          environment("prod-1", "Customer Portal", "prod"),
          environment("disabled-1", "Disabled environment", "stg", true),
        ],
      },
    ];
  });

  it("matches the original console commands and keeps layer-specific actions out", () => {
    showPalette();
    for (const name of [
      "Create Project",
      "View Profile",
      "Filter by Environment",
      "Show Workspace City",
      "Switch to Dark Theme",
      "Use System Theme",
    ]) {
      expect(screen.getByText(name, { exact: true })).toBeInTheDocument();
    }
    expect(screen.queryByText("Start Migration", { exact: true })).not.toBeInTheDocument();
    expect(screen.queryByText("Switch to Light Theme", { exact: true })).not.toBeInTheDocument();
  });

  it("reserves arrows for steps that stay inside the palette", () => {
    showPalette();
    expect(row("Filter by Environment").querySelector('[data-slot="row-arrow"]')).not.toBeNull();
    expect(row("Create Project").querySelector('[data-slot="row-arrow"]')).toBeNull();
    expect(row("View Profile").querySelector('[data-slot="row-arrow"]')).toBeNull();
  });

  it("ranks an exact search match first without duplicate groups", async () => {
    const user = userEvent.setup();
    showPalette();
    await user.type(screen.getByRole("combobox"), "create project");
    expect(screen.getAllByRole("option")[0]).toHaveTextContent("Create Project");
    expect(screen.getAllByText("Create Project", { exact: true })).toHaveLength(1);
  });

  it("opens the environment filter step and applies the chosen value to the console URL", async () => {
    const user = userEvent.setup();
    showPalette();
    await user.click(screen.getByText("Filter by Environment", { exact: true }));
    expect(screen.getByRole("button", { name: "Back" })).toBeInTheDocument();
    const dialog = screen.getByRole("dialog", { name: "Filter by Environment" });
    await user.click(within(dialog).getByText("Production", { exact: true }));
    expect(h.navigate).toHaveBeenCalledWith("/app/console?environment=prod");
  });

  it("uses Escape to go back before closing the menu", async () => {
    const user = userEvent.setup();
    showPalette();
    await user.click(screen.getByText("Filter by Environment", { exact: true }));
    await user.keyboard("{Escape}");
    expect(screen.getByRole("dialog", { name: "Run a command" })).toBeInTheDocument();
    await user.keyboard("{Escape}");
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("switches theme and remembers the action in Recent on reopening", async () => {
    const user = userEvent.setup();
    showPalette();
    await user.click(screen.getByText("Switch to Dark Theme", { exact: true }));
    expect(h.setTheme).toHaveBeenCalledWith("dark");
    await user.click(screen.getByRole("button", { name: "Open commands" }));
    const recent = screen.getByText("Recent", { exact: true }).closest("[cmdk-group]")!;
    expect(
      within(recent as HTMLElement).getByText("Switch to Dark Theme", { exact: true }),
    ).toBeInTheDocument();
    expect(screen.getAllByText("Switch to Dark Theme", { exact: true })).toHaveLength(1);
  });

  it("binds the city shortcut once", () => {
    showPalette();
    fireEvent.keyDown(window, { key: "l", ctrlKey: true, shiftKey: true });
    expect(h.toggleCity).toHaveBeenCalledOnce();
  });

  it("hides inaccessible shared projects and disabled environments", async () => {
    const user = userEvent.setup();
    h.groups.push({
      tenantGroupId: "shared",
      isShared: true,
      accessPolicies: [],
      nonSharedProject: [],
      projects: [environment("shared-dev", "Restricted project", "dev")],
    });
    showPalette();
    expect(screen.queryByText("Restricted project", { exact: true })).not.toBeInTheDocument();
    await user.type(screen.getByRole("combobox"), "Disabled environment");
    expect(screen.queryByRole("option")).not.toBeInTheDocument();
  });
});
