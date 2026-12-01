import { fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { SelfProject } from "./self-project";
import type { IProject, IProjectGroup } from "./console-models";

const mocks = vi.hoisted(() => ({ projects: vi.fn(), retry: vi.fn() }));
vi.mock("@seliseblocks/genesis-os/hooks", async (original) => ({
  ...(await original<typeof import("@seliseblocks/genesis-os/hooks")>()),
  useGetProjects: () => mocks.projects(),
  useIsMobile: () => false,
}));

const group = (index: number, overrides: Partial<IProjectGroup> = {}): IProjectGroup => ({
  tenantGroupId: `group-${index}`,
  isShared: false,
  nonSharedProject: [],
  description: "An application workspace",
  projects: [
    {
      itemId: `project-${index}`,
      tenantId: `tenant-${index}`,
      tenantGroupId: `group-${index}`,
      name: `Project ${index}`,
      environment: "dev",
      lastUpdatedDate: "2026-11-01T00:00:00Z",
      applications: [],
    } as unknown as IProject,
  ],
  ...overrides,
});

const showConsole = (props: React.ComponentProps<typeof SelfProject> = {}) =>
  render(
    <MemoryRouter>
      <TooltipProvider>
        <Routes>
          <Route path="/" element={<SelfProject canCreateProject {...props} />} />
          <Route path="/app/:projectId/dashboard" element={<h1>Environment dashboard</h1>} />
          <Route
            path="/app/project/:groupId/environments"
            element={<h1>Project configuration</h1>}
          />
          <Route path="/app/create-project" element={<h1>Create a project</h1>} />
        </Routes>
      </TooltipProvider>
    </MemoryRouter>,
  );

describe("OS console", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    localStorage.clear();
    mocks.projects.mockReturnValue({
      data: [group(1)],
      isLoading: false,
      isFetching: false,
      refetch: mocks.retry,
    });
  });

  it("keeps loaded projects visible while their data refreshes", () => {
    mocks.projects.mockReturnValue({ data: [group(1)], isLoading: false, isFetching: true });
    showConsole();
    expect(screen.getByText("Project 1")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Your projects" })).toBeInTheDocument();
  });

  it("offers retry rather than an empty welcome when loading fails", () => {
    mocks.projects.mockReturnValue({ isLoading: false, isError: true, refetch: mocks.retry });
    showConsole();
    expect(
      screen.getByRole("heading", { name: "Projects could not be loaded" }),
    ).toBeInTheDocument();
    expect(screen.queryByText("Welcome to SELISE Blocks")).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(mocks.retry).toHaveBeenCalledOnce();
  });

  it("persists the chosen project view", () => {
    const first = showConsole();
    fireEvent.click(screen.getByRole("button", { name: "List view" }));
    expect(screen.getByRole("table", { name: "Project list" })).toBeInTheDocument();
    first.unmount();
    showConsole();
    expect(screen.getByRole("button", { name: "List view" })).toHaveAttribute(
      "aria-pressed",
      "true",
    );
    expect(screen.getByRole("table", { name: "Project list" })).toBeInTheDocument();
  });

  it("counts only owned projects toward the creation limit", () => {
    mocks.projects.mockReturnValue({
      data: [
        group(0),
        ...Array.from({ length: 10 }, (_, index) => group(index + 1, { isShared: true })),
      ],
      isLoading: false,
    });
    showConsole();
    expect(screen.getByRole("button", { name: "Create project" })).toBeEnabled();
  });

  it("disables creation at the owned-project limit", () => {
    mocks.projects.mockReturnValue({
      data: Array.from({ length: 10 }, (_, index) => group(index)),
      isLoading: false,
    });
    showConsole();
    expect(screen.getByRole("button", { name: "Create project" })).toBeDisabled();
  });

  it("does not open a shared project's configuration without an access grant", () => {
    mocks.projects.mockReturnValue({
      data: [group(1, { isShared: true, accessPolicies: [] })],
      isLoading: false,
    });
    showConsole();
    expect(screen.getByRole("button", { name: "Project access unavailable" })).toBeDisabled();
  });

  it("opens an active environment and leaves disabled environments unavailable", () => {
    const project = group(1);
    mocks.projects.mockReturnValue({
      data: [{ ...project, projects: [{ ...project.projects[0], isDisabled: true }] }],
      isLoading: false,
    });
    const disabled = showConsole();
    const chip = screen
      .getAllByRole("button")
      .find((button) => button.hasAttribute("aria-disabled"))!;
    fireEvent.click(chip);
    expect(
      screen.queryByRole("heading", { name: "Environment dashboard" }),
    ).not.toBeInTheDocument();
    disabled.unmount();
    mocks.projects.mockReturnValue({ data: [project], isLoading: false });
    showConsole();
    const openChip = screen
      .getAllByRole("button")
      .find((button) => button.getAttribute("title")?.startsWith("Open "))!;
    fireEvent.click(openChip);
    expect(screen.getByRole("heading", { name: "Environment dashboard" })).toBeInTheDocument();
  });
});
