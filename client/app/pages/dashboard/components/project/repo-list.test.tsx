import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IEnvRepository, IProject } from "@/models/project.model";

// The point of this file is the REAL ProjectRepoList: the synthetic parent in
// repo-table.test.tsx proves the pattern, but only this proves the component that ships.
const h = vi.hoisted(() => ({ isFetching: false, isLoading: false }));

vi.mock("@/hooks/use-project", () => ({
  useGetEnvRepositories: () => ({
    data: { data: h.repositories, errors: null, isSuccess: true },
    isLoading: h.isLoading,
    isFetching: h.isFetching,
  }),
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const Passthrough = ({ children }: { children?: React.ReactNode }) => <>{children}</>;
  return {
    ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
    Tooltip: Passthrough,
    TooltipTrigger: Passthrough,
    TooltipContent: Passthrough,
    TooltipProvider: Passthrough,
  };
});

vi.mock("@seliseblocks/genesis-os/components", () => ({
  DashboardSectionCard: ({ title, children }: { title: string; children: React.ReactNode }) => (
    <section>
      <h2>{title}</h2>
      {children}
    </section>
  ),
}));

vi.mock("@seliseblocks/genesis-os/utils", () => ({ formatFullDate: () => "FMT-DATE" }));
// Stands in for the dialog and its local state: the marker survives only if the dialog
// stays mounted, which is what keeps a refused save's row errors on screen (#330 D6).
vi.mock("../custom-domain/dialog", async () => {
  const { useState } = await import("react");
  return {
    SetCustomDomainDialog: ({
      open,
      repo,
      onOpenChange,
    }: {
      open: boolean;
      repo: IEnvRepository | null;
      onOpenChange: (open: boolean) => void;
    }) => {
      const [mountedFor] = useState(() => repo?.repoName ?? "none");
      return open ? (
        <div data-testid="domain-dialog">
          dialog:{repo?.repoName} mounted-for:{mountedFor}
          <button onClick={() => onOpenChange(false)}>close dialog</button>
        </div>
      ) : null;
    },
  };
});

import { ProjectRepoList } from "./repo-list";

const repositories = Array.from({ length: 12 }, (_item, index) => ({
  repoName: `repo-${index + 1}`,
  defaultDeploymentUrl: `repo-${index + 1}.default.dev`,
  customDeploymentUrl: "",
  lastDeploymentDate: "2024-06-01T10:00:00",
})) as unknown as IEnvRepository[];

// Assigned onto the hoisted holder so the mock factory (hoisted above this file's body)
// can reach it.
(h as unknown as { repositories: IEnvRepository[] }).repositories = repositories;

const project = {
  tenantId: "tenant-1",
  environment: "dev",
  applications: [],
} as unknown as IProject;

const paginationNav = () => screen.getByRole("navigation", { name: /pagination/i });
const pageIndicator = () => within(paginationNav()).getByText(/^Page \d+ of \d+$/);
const nextButton = () => {
  const buttons = within(paginationNav()).getAllByRole("button") as HTMLButtonElement[];
  expect(buttons).toHaveLength(4);
  return buttons[2];
};

describe("ProjectRepoList", () => {
  beforeEach(() => {
    h.isFetching = false;
    h.isLoading = false;
    (h as unknown as { repositories: IEnvRepository[] }).repositories = repositories;
    vi.clearAllMocks();
  });

  it("holds the reader's page across a background refetch", async () => {
    // repo-list swaps the entire table for a skeleton while isFetching is true, which
    // unmounts ProjectRepoTable. The page index lives here precisely so that survives.
    const user = userEvent.setup();
    const { rerender } = render(<ProjectRepoList project={project} isLoading={false} />);

    await user.click(nextButton());
    expect(pageIndicator().textContent).toBe("Page 2 of 3");

    // isLoading stays FALSE: the hook's isFetching must be what selects the skeleton,
    // otherwise dropping isFetchingEnvRepos from that gate would still pass this test.
    h.isFetching = true;
    rerender(<ProjectRepoList project={project} isLoading={false} />);
    expect(screen.queryByRole("navigation", { name: /pagination/i })).toBeNull();

    h.isFetching = false;
    rerender(<ProjectRepoList project={project} isLoading={false} />);

    expect(pageIndicator().textContent).toBe("Page 2 of 3");
    expect(screen.getByText("repo-6")).toBeTruthy();
    expect(screen.queryByText("repo-1")).toBeNull();
  });

  it("shows the first page on a fresh mount", () => {
    render(<ProjectRepoList project={project} isLoading={false} />);
    expect(pageIndicator().textContent).toBe("Page 1 of 3");
    expect(screen.getByText("repo-1")).toBeTruthy();
  });

  it("preserves repository search across the table's background-refetch remount", async () => {
    const user = userEvent.setup();
    const { rerender } = render(<ProjectRepoList project={project} isLoading={false} />);

    const input = screen.getByPlaceholderText("Search repositories...") as HTMLInputElement;
    await user.type(input, "REPO-12");
    await waitFor(() => expect(screen.getByText("repo-12")).toBeTruthy());
    expect(screen.queryByText("repo-1")).toBeNull();

    h.isFetching = true;
    rerender(<ProjectRepoList project={project} isLoading={false} />);
    expect(screen.queryByPlaceholderText("Search repositories...")).toBeNull();

    h.isFetching = false;
    rerender(<ProjectRepoList project={project} isLoading={false} />);

    const remountedInput = screen.getByPlaceholderText(
      "Search repositories...",
    ) as HTMLInputElement;
    expect(remountedInput.value).toBe("REPO-12");
    expect(screen.getByText("repo-12")).toBeTruthy();
    expect(screen.queryByText("repo-1")).toBeNull();
  });
  it("keeps the Custom domains dialog open across the refetch a save starts (#330 D6)", async () => {
    const user = userEvent.setup();
    const { rerender } = render(<ProjectRepoList project={project} isLoading={false} />);

    await user.click(screen.getAllByRole("button", { name: "Set" })[0]);
    const before = screen.getByTestId("domain-dialog").textContent;
    expect(before).toContain("dialog:repo-1");

    h.isFetching = true;
    rerender(<ProjectRepoList project={project} isLoading={false} />);
    expect(screen.getByTestId("domain-dialog").textContent).toBe(before);

    h.isFetching = false;
    rerender(<ProjectRepoList project={project} isLoading={false} />);
    expect(screen.getByTestId("domain-dialog").textContent).toBe(before);

    await user.click(screen.getByRole("button", { name: "close dialog" }));
    expect(screen.queryByTestId("domain-dialog")).toBeNull();
  });

  it("keeps the #repositories target while the list refetches (#330 H12)", () => {
    const { container, rerender } = render(<ProjectRepoList project={project} isLoading={false} />);
    expect(container.querySelector("section#repositories")).not.toBeNull();

    h.isFetching = true;
    rerender(<ProjectRepoList project={project} isLoading={false} />);
    expect(container.querySelector("section#repositories")).not.toBeNull();

    rerender(<ProjectRepoList project={project} isLoading />);
    expect(container.querySelector("section#repositories")).not.toBeNull();
  });
});
