import { render, screen, waitFor } from "@testing-library/react";
import { createMemoryRouter, RouterProvider, useLocation } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  getProjects: vi.fn(),
  toast: vi.fn(),
  storeProjects: [] as { itemId: string }[],
}));

vi.mock("@/services/project.service", () => ({ projectService: { getProjects: h.getProjects } }));
vi.mock("@/hooks/use-toast", () => ({ showErrorToast: h.toast }));
vi.mock("@seliseblocks/genesis-os/store", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os/store")>();
  return {
    ...actual,
    useProjectStore: Object.assign(() => ({}), { getState: () => ({ projects: h.storeProjects }) }),
  };
});

import { GoRoute, resolveOldConsoleUrl } from "./go-route";

const known = async () => true;
const unknown = async () => false;

describe("resolveOldConsoleUrl", () => {
  it("keeps the old path for data and localization, with query and hash", async () => {
    expect(await resolveOldConsoleUrl("data", "env-1", "storage", "?path=a", "#x", known)).toBe(
      "/app/env-1/storage?path=a#x",
    );
    expect(
      await resolveOldConsoleUrl("localization", "env-1", "services/language/logs", "?a=1&b=2", "", known),
    ).toBe("/app/env-1/services/language/logs?a=1&b=2");
  });

  it("puts monitor under /monitor/, including the environment home", async () => {
    expect(await resolveOldConsoleUrl("monitor", "env-1", "monitor/m1", "", "#h", known)).toBe(
      "/app/env-1/monitor/monitor/m1#h",
    );
    expect(await resolveOldConsoleUrl("monitor", "env-1", "", "", "", known)).toBe("/app/env-1/monitor/dashboard");
    expect(await resolveOldConsoleUrl("monitor", "env-1", "dashboard", "", "", known)).toBe(
      "/app/env-1/monitor/dashboard",
    );
  });

  it("maps logic to its relative paths under the environment, and its profile page to os's", async () => {
    expect(await resolveOldConsoleUrl("logic", "env-1", "workflow/w1", "?tab=runs", "", known)).toBe(
      "/app/env-1/workflow/w1?tab=runs",
    );
    expect(await resolveOldConsoleUrl("logic", "env-1", "profile", "", "", known)).toBe("/app/profile");
  });

  it("goes to the environment home when the old URL had no sub-path", async () => {
    expect(await resolveOldConsoleUrl("data", "env-1", "", "?a=1", "", known)).toBe("/app/env-1?a=1");
  });

  it("goes to console home for an unknown environment or an unknown area", async () => {
    expect(await resolveOldConsoleUrl("data", "nope", "storage", "?path=a", "#x", unknown)).toBe("/app/console");
    expect(await resolveOldConsoleUrl("bogus", "env-1", "storage", "", "", known)).toBe("/app/console");
  });
});

function Where() {
  const { pathname, search, hash } = useLocation();
  return <div data-testid="where">{`${pathname}${search}${hash}`}</div>;
}

function renderAt(url: string) {
  const router = createMemoryRouter(
    [
      { path: "/app/go/:area/:itemId/*", element: <GoRoute /> },
      { path: "*", element: <Where /> },
    ],
    { initialEntries: [url] },
  );
  render(<RouterProvider router={router} />);
}

describe("GoRoute", () => {
  beforeEach(() => {
    h.getProjects.mockReset();
    h.toast.mockReset();
    h.storeProjects = [];
  });

  it("looks the environment up and navigates, keeping query and hash", async () => {
    h.getProjects.mockResolvedValue([{ projects: [{ itemId: "env-1" }, { itemId: "env-2" }] }]);
    renderAt("/app/go/data/env-1/storage?path=a#x");
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/env-1/storage?path=a#x");
    expect(h.toast).not.toHaveBeenCalled();
  });

  it("does not call the API when the project store already knows the environment", async () => {
    h.storeProjects = [{ itemId: "env-1" }];
    renderAt("/app/go/localization/env-1/services/language");
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/env-1/services/language");
    expect(h.getProjects).not.toHaveBeenCalled();
  });

  it("finds an environment on a later page of project groups", async () => {
    const full = Array.from({ length: 100 }, (_, i) => ({ projects: [{ itemId: `other-${i}` }] }));
    h.getProjects.mockImplementation(async (page: number) =>
      page === 0 ? full : [{ projects: [{ itemId: "env-9" }] }],
    );
    renderAt("/app/go/data/env-9/storage");
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/env-9/storage");
    expect(h.getProjects).toHaveBeenCalledTimes(2);
    expect(h.getProjects.mock.calls[1][0]).toBe(1);
  });

  it("stops paging at the first short page", async () => {
    h.getProjects.mockResolvedValue([{ projects: [{ itemId: "env-1" }] }]);
    renderAt("/app/go/data/missing/storage");
    await screen.findByTestId("where");
    expect(h.getProjects).toHaveBeenCalledTimes(1);
  });

  it("sends an unknown environment to console home with a message", async () => {
    h.getProjects.mockResolvedValue([{ projects: [{ itemId: "env-1" }] }]);
    renderAt("/app/go/data/missing/storage");
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/console");
    await waitFor(() => expect(h.toast).toHaveBeenCalledTimes(1));
  });

  it("sends the user home with a message when the lookup fails", async () => {
    h.getProjects.mockRejectedValue(new Error("down"));
    renderAt("/app/go/monitor/env-1/monitor");
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/console");
    await waitFor(() => expect(h.toast).toHaveBeenCalledTimes(1));
  });
});
